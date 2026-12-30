"""Export only numeric data and fixed health flags. A run with warnings is diagnostic only."""
import argparse
import csv
import json
import math
import re
from pathlib import Path
from statistics import mean

CONDITIONS = ("lungdamage", "liverdamage", "kidneydamage", "heartdamage",
              "bonedamage", "neurotrauma", "hypoxemia", "acidosis")


def medical_summary(log):
    if log.splitlines().count("RA_NT_MEDICAL attempted=128 strength=10") != 1:
        raise ValueError("missing medical setup")
    states = {0: {}, 600: {}}
    for line in log.splitlines():
        if not line.startswith("RA_NT_STATE "):
            continue
        marker = re.fullmatch(r"RA_NT_STATE step=(0|600) key=([a-z]+) positive=([0-9]+) sum=([0-9.Ee+-]+)", line)
        if not marker:
            raise ValueError("invalid medical observation")
        step, key, count, strength = marker.groups()
        group = states[int(step)]
        n, value = int(count), float(strength)
        if (key not in CONDITIONS or key in group or n > 16 or not math.isfinite(value)
                or value < 0 or (value == 0) != (n == 0)):
            raise ValueError("inconsistent medical state")
        group[key] = dict(positive=n, strength_sum=value)
    if any(set(group) != set(CONDITIONS) for group in states.values()):
        raise ValueError("incomplete medical census")
    return dict(attempted=128, strength=10, endpoints=list(states.values()))


BUILDS = ("v11541-dev-1000-18", "v11541-dev-1000-20", "v11541-rc-1000-2", "v11541-rc-1000-3", "v11541-dev-1000-21")


def summarize(log, sample, arm=None, layout=None, build=BUILDS[1]):
    def one(pattern):
        matches = re.findall(pattern, log, re.M)
        if len(matches) != 1:
            raise ValueError("missing or duplicate marker: " + pattern)
        return matches[0]

    one(r"^RA_NT complete$")
    one(r"^Barotrauma Dedicated Server 1\.15\.41\.0 .*revision c2f136acb6\)$")
    medical = arm in ("medical-A", "medical-R")
    core = medical or arm in ("core-A", "core-R")
    if medical != ("RA_NT_MEDICAL" in log or "RA_NT_STATE" in log):
        raise ValueError("medical arm mismatch")
    supplied = core or arm in ("A", "R")
    if not supplied and arm not in (None, "minimal"):
        raise ValueError("unknown arm")
    ra = re.findall(r"^\[ReboundGuard\] loaded; .*", log, re.M)
    if len(ra) != int(arm in (None, "R", "core-R", "medical-R")):
        raise ValueError("RA arm mismatch")
    if ra:
        if build not in BUILDS:
            raise ValueError("unrecognized RA build")
        one(r"^\[ReboundGuard\] loaded; .*build="+re.escape(build)+r"; .*role=server; .*")
    extra = {}
    if ra:
        extra["ra_build"] = build
    if core:
        one(r"^- Not running any C# Addons$")
        one(r"^- Not running any Lua Addons$")
        one(r"^\[SV\] \[Lua\] - Run LocalMods/LuaCsForBarotraumaPlugin/Lua/LuaSetup\.lua$")
        if ("RA_NT_API" in log or "Error loading NeuroTutorial" in log or
                re.search(r"^\+ .+ V .+$|^- Running .+ Addons|Run LocalMods/(?!LuaCsForBarotraumaPlugin/|ReboundGuard/|3744761298/)", log, re.M)):
            raise ValueError("unexpected addon in core run")
        if ra:
            one(r"^\[ReboundGuard\] loaded; .*profile=optimized .*gc pacing threshold_mib=0(?:;.*)?$")
        extra.update(arm=arm, core_only=True)
        if medical:
            extra["medical"] = medical_summary(log)
    elif arm:
        one(r"^\[SV\] \[Lua\] - Run LocalMods/3849182288/Lua/Autorun/init\.lua$")
        probes = {}
        for point in ("init", "round", "delayed"):
            old, new = one(fr"^\[SV\] \[Lua\] RA_NT_API point={point} legacy=(true|false) current=(true|false)$")
            probes[point] = dict(legacy=old == "true", current=new == "true")
        extra.update(arm=arm, api=probes)
    elif "RA_NT_API" in log:
        raise ValueError("specify probe arm")
    if not supplied and ("RA_NT_FILL" in log or "RA_NT_SUPPLIES" in log):
        raise ValueError("unexpected load")
    one(r"^  Round started\.$")
    version = one(r"^/// Running Neurotrauma V ([0-9.]+) ///$")
    counts = []
    for step in (0, 600):
        counts.append(list(map(int, one(fr"^RA_NT step={step} humans=16 actors=16 items=(\d+) afflictions=(\d+) nt=1\.0\.0\.0$"))))
    if supplied:
        settled, *sizes = one(r"^RA_NT_FILL (?:settled=(120) )?before=(\d+) added=(\d+) after=(\d+)$")
        before, added, after = map(int, sizes)
        low, high = map(int, one(r"^RA_NT_SUPPLIES min=(\d+) max=(\d+)$"))
        if before + added != 8192 or not added or any(not low <= n <= high for n, _ in counts):
            raise ValueError("invalid inventory markers")
        if core and (settled != "120" or version != "2.1.1"):
            raise ValueError("unexpected core warmup or runtime banner")
        extra.update(settle_steps=int(settled or 0), before=before, added=added, after=after, minimum=low, maximum_items=high,
                     fixed_inventory=after == low == high == 8192)
    if layout is not None or "RA_NT_LAYOUT" in log:
        if (not medical or layout not in ("loose","stored") or not extra["fixed_inventory"]
                or added < 4096 + 256):
            raise ValueError("wrong layout workload")
        markers = [line for line in log.splitlines() if "RA_NT_LAYOUT" in line]
        if markers != [f"RA_NT_LAYOUT step={step} mode={layout} verified=4096 crates=256"
                       for step in (0,600)]:
            raise ValueError("layout evidence missing or inconsistent")
        extra["layout"] = dict(mode=layout, verified_items=4096, crates=256, loose_padding=added-4352)
    rows = list(csv.reader(sample.splitlines()))
    if len(rows) != 601 or rows[0] != "tick,elapsed,frequency,thread_bytes,pause_100ns".split(","):
        raise ValueError("incomplete NT sample")
    values = []
    for i, row in enumerate(rows[1:], 1):
        if not all(re.fullmatch("[0-9]+", x) for x in row):
            raise ValueError("not numeric")
        tick, dt, hz, size, pause = map(int,row)
        if tick != i or not dt or hz != 1000000000:
            raise ValueError("wrong time base or missing tick")
        values.append((1000*dt/hz, size, pause))
    if arm:
        # Retain the original tick order for correlating spikes. GC is process-wide.
        def spike(i):
            dt, size, pause = values[i]
            return dict(tick=i+1, ms=dt, thread_bytes=size, gc_ms=pause/10000)
        extra.update(slowest=spike(max(range(len(values)), key=lambda i: values[i][0])),
                     most_allocated=spike(max(range(len(values)), key=lambda i: values[i][1])),
                     intervals_gc_at_least_100ms=sum(p >= 1000000 for _, _, p in values))
    times = sorted(x[0] for x in values)
    warnings = dict(tutorial="Error loading NeuroTutorial" in log,
                    missing_file="not found." in log, boxed_path="lua/Scripts/tofunction.lua not found" in log,
                    exceptions="Exception:" in log, steam_unavailable="Steam registering skipped" in log)
    return dict(nt_banner=version, lua_addons=len(re.findall(r"^\+ .+ V .+$",log,re.M)),
                warnings=warnings, items_afflictions=counts, intervals=len(times),
                mean_ms=round(mean(times),4), rate=round(1000/mean(times),3),
                p95=times[math.ceil(.95*len(times))-1], p99=times[math.ceil(.99*len(times))-1],
                maximum=max(times), over_60hz=sum(x>1000/60 for x in times),
                bytes_per_interval=round(mean(x[1] for x in values)),
                gc_pause_ms=sum(x[2] for x in values)/10000, **extra)


def join_callbacks(sample, callbacks):
    packages = json.loads(Path(__file__).with_name("workshop.json").read_text())["packages"]
    allowed = {"0"} | {p["id"] for p in packages}
    ticks = list(csv.reader(sample.splitlines()))[1:]
    rows = list(csv.reader(callbacks.splitlines()))
    if len(rows) != 601 or len(ticks) != 600 or rows[0] != (
            "tick,calls,bytes,duration,largest,largest_duration,package,entry".split(",")):
        raise ValueError("wrong callback table")
    peak = max(range(len(ticks)), key=lambda i: int(ticks[i][3]))
    total = 0
    # Only the largest single allocation per step is attributed. Never count all
    # Lua calls in that step as belonging to the same addon.
    leaders = {}
    for i, (tick, row) in enumerate(zip(ticks, rows[1:])):
        if (len(row) != 8 or not all(re.fullmatch("[0-9]+", x) for x in row[:-1])
                or not re.fullmatch("-1|[0-9]+", row[-1]) or row[6] not in allowed):
            raise ValueError("unexpected callback marker")
        number, calls, size, dt, largest, longest, package, entry = map(int, row)
        if (number != i+1 or number != int(tick[0]) or not largest <= size <= int(tick[3])
                or not longest <= dt <= int(tick[1]) or not calls and (size or dt)):
            raise ValueError("inconsistent callback interval")
        total += calls
        if largest:
            leader = leaders.setdefault(str(package), dict(steps=0, bytes=0, duration=0))
            leader["steps"] += 1
            leader["bytes"] += largest
            leader["duration"] += longest
        if i == peak:
            result = dict(tick=number, bridge_bytes=size, largest_bytes=largest,
                          largest_ms=round(1000*longest/int(tick[2]), 3),
                          package=package, entry=entry)
    if not total:
        raise ValueError("no Lua bridge samples")
    return dict(calls=total, at_allocation_peak=result, largest_call_per_step=leaders)


def callback_run(log, sample, callbacks):
    hooks = re.findall(r"^RA_NT_HOOK assemblies=(\d+) targets=(\d+)$", log, re.M)
    if (len(hooks) != 1 or not 0 < int(hooks[0][1]) <= int(hooks[0][0])
            or log.splitlines().count("RA_NT_HOOK observed=True") != 1):
        raise ValueError("inactive or ambiguous callback probe")
    addon = len(re.findall(r"^\+ NT First Responder V 2\.0\.2$", log, re.M))
    if addon > 1 or bool(addon) != ("[NTFR] V 2.0.2 loaded" in log):
        raise ValueError("inconsistent NTFR startup")
    result = join_callbacks(sample, callbacks)
    if not addon and "3843288059" in result["largest_call_per_step"]:
        raise ValueError("NTFR callback without startup evidence")
    result.update(ntfr_202_banner=bool(addon), targets=int(hooks[0][1]))
    return result


def bridge_run(log, callbacks, bridge, peak):
    hooks = re.findall(r"^RA_NT_BRIDGE targets=([1-9][0-9]*)$", log, re.M)
    rows = list(csv.reader(bridge.splitlines()))
    calls = list(csv.reader(callbacks.splitlines()))[1:]
    fields = ("tick,convert,convert_bytes,descriptor,descriptor_bytes,resolve,resolve_bytes,"
              "index,index_bytes,item,character,repeat,missing").split(",")
    if len(hooks) != 1 or len(rows) != 601 or len(calls) != 600 or rows[0] != fields:
        raise ValueError("missing or invalid bridge probe")
    observed = set()
    for i, (raw, call) in enumerate(zip(rows[1:], calls), 1):
        if len(raw) != len(fields) or not all(re.fullmatch("[0-9]+", v) for v in raw):
            raise ValueError("invalid bridge row")
        row = dict(zip(fields, map(int, raw)))
        if (row["tick"] != i or int(call[0]) != i or row["item"]+row["character"] > row["descriptor"]
                or row["missing"] > row["descriptor"] or row["repeat"] > max(0, row["descriptor"]-1)):
            raise ValueError("inconsistent descriptor census")
        for key in ("convert", "descriptor", "resolve", "index"):
            size = row[key+"_bytes"]
            if size > int(call[4]) or (size and not row[key]):
                raise ValueError("allocation outside callback")
            if row[key]:
                observed.add(key)
        if i == peak:
            selected = row
    if not observed or not 1 <= peak <= len(calls):
        raise ValueError("no bridge attribution")
    return dict(targets=int(hooks[0]), observed=sorted(observed), at_allocation_peak=selected)


def member_run(log, callbacks, members):
    markers = re.findall(r"^RA_NT_MEMBERS targets=([1-9][0-9]*)$", log, re.M)
    rows = list(csv.reader(members.splitlines()))
    labels = set("""other Prefab Identifier Name Value HasTag Tags Id ID Removed WorldPosition Position Submarine CurrentHull ParentInventory OwnInventory Inventory Container ItemList CharacterList IsDead IsHuman IsBot IsPlayer TeamID CharacterHealth Afflictions GetAffliction GetComponent GetComponentString GetComponents GetItemAt GetItemsAt FindItemByIdentifier AllItems AllItemsMod SlotCount Capacity IsEmpty Condition MaxCondition ConditionPercentage IsFull X Y Length Count GetType ToString IsEquipped IsInInventory IsContainedIn IsActive IsInteractable IsInWater HasIdentifier""".split())
    if len(markers) != 1 or len(rows) < 2 or rows[0] != "tick,largest,member,calls,same_receiver,adjacent".split(","):
        raise ValueError("missing member census")
    calls = list(csv.reader(callbacks.splitlines()))[1:]
    selected = max(calls, key=lambda row: int(row[4]))
    seen = set()
    totals = [0, 0, 0]
    for row in rows[1:]:
        if (len(row) != 6 or row[0] != selected[0] or row[1] != selected[4]
                or row[2] not in labels or row[2] in seen
                or not all(re.fullmatch("[0-9]+", value) for value in row[3:])):
            raise ValueError("invalid member attribution")
        seen.add(row[2])
        count, same, adjacent = map(int, row[3:])
        if not count or not adjacent <= same <= count or (row[2] == "other" and adjacent):
            raise ValueError("invalid member counts")
        totals = [a+b for a,b in zip(totals, (count, same, adjacent))]
    if totals[1] >= totals[0]:
        raise ValueError("first lookup cannot have a previous receiver")
    extra = {}
    if "RA_NT_OWN" in log:
        fields = "calls unique empty missing singleton nonsingleton other bytes".split()
        pattern = "^RA_NT_OWN " + " ".join(key+r"=([0-9]+)" for key in fields) + "$"
        stats = re.findall(pattern, log, re.M)
        if len(stats) != 1:
            raise ValueError("invalid inventory marker")
        own = dict(zip(fields, map(int, stats[0])))
        attempts = sum(int(r[3]) for r in rows[1:] if r[2] == "OwnInventory")
        if (not own["unique"] <= own["calls"] <= attempts
                or own["empty"] > own["calls"] or bool(own["calls"]) != bool(own["unique"])
                or sum(own[k] for k in fields[3:7]) != own["empty"]
                or (not own["empty"] and own["bytes"])):
            raise ValueError("inconsistent inventory results")
        extra["inventory"] = own
    return dict(tick=int(selected[0]), package=int(selected[6]), calls=totals[0],
                same_receiver=totals[1], adjacent=totals[2], **extra)


def constraint_evidence(log, diagnostic):
    # Match the local run without exporting its timestamp, PID, or path.
    names = re.findall(r"metrics_csv=([^;\n]+);", log)
    cpus = re.findall(r"environment: .*role=server; .*processors=([0-9]+);", diagnostic)
    if len(names) != 1 or not names[0].endswith("_metrics.csv") or len(cpus) != 1 or (
            diagnostic.count("metrics_csv="+names[0]+";") != 1):
        raise ValueError("unmatched RA diagnostics")
    prepared = diagnostic.count("native constraint preparation parallel path installed")
    ordered = diagnostic.count("ordered parallel velocity solver installed")
    omitted = re.findall(r"native serial constraints; parallel hooks omitted; processors=(\d+)", diagnostic)
    split = re.findall(r"native serial constraints; omitted=(preparation|solver); processors=(\d+)", diagnostic)
    markers = diagnostic.count("native serial constraints;")
    if markers != len(omitted) + len(split) or markers > 1:
        raise ValueError("ambiguous constraint installation")
    mode, cpu = split[0] if split else ("both" if omitted else "none", omitted[0] if omitted else None)
    expected = {"none": (1, 1), "both": (0, 0), "preparation": (0, 1), "solver": (1, 0)}
    if (prepared, ordered) != expected[mode]:
        raise ValueError("unexpected installed hooks")
    if int(cpus[0]) < 1 or (markers and (cpu != cpus[0] or int(cpu) >= 4)):
        raise ValueError("unexpected CPU gate")
    return dict(processors=int(cpus[0]), parallel_hooks_installed=bool(prepared and ordered),
                preparation_installed=bool(prepared), solver_installed=bool(ordered), omitted=mode)


def guard_evidence(diagnostic):
    """Export fixed categories only. Absence of an install marker is not success."""
    prefix = 'item spawn event order: '
    fallback = 'original path, unverified method or patch conflict at '
    matches = [line.split(prefix, 1)[1] for line in diagnostic.splitlines() if prefix in line]
    tags = []
    for reason in matches:
        if reason == 'installed after six method checks':
            tags.append(dict(state='installed'))
        elif reason == 'shared guard already active':
            tags.append(dict(state='shared'))
        elif reason.startswith(fallback):
            match = re.fullmatch(r'([0-5]) reason=(missing|unreadable|foreign_patch|fingerprint actual=S[0-9A-F]{64})',
                                 reason[len(fallback):])
            if not match:
                raise ValueError('invalid dev21 spawn marker')
            tags.append(dict(state='fallback', index=int(match[1]), reason=match[2].split()[0]))
    if len(tags) > 1:
        raise ValueError('ambiguous spawn installation')
    dispatch = 'live item dispatch: '
    return dict(spawn=tags[0] if tags else dict(state='unobserved'),
                dispatch_installs=diagnostic.count(dispatch+'installed'),
                dispatch_map_conflicts=diagnostic.count(dispatch+'native (competing map update)'),
                dispatch_retirements=diagnostic.count(dispatch+'returning to native ('))


def phase_summary(sample, phases, mode='inclusive-v1'):
    if mode not in ('inclusive-v1','crew-v1'):
        raise ValueError('unknown phase mode')
    names = ('characters', 'map', 'health', 'effects') if mode == 'inclusive-v1' else ('characters', 'health', 'effects')
    fields = ['tick'] + [n+'_'+k for n in names for k in ('calls', 'ns')]
    rows = list(csv.reader(phases.splitlines()))
    intervals = list(csv.DictReader(sample.splitlines()))
    if len(rows) != 601 or rows[0] != fields or len(intervals) != 600:
        raise ValueError('incomplete phase data')
    records = []
    for i, (raw, interval) in enumerate(zip(rows[1:], intervals), 1):
        if len(raw) != len(fields) or not all(re.fullmatch('[0-9]+', v) for v in raw):
            raise ValueError('invalid phase counter')
        row = dict(zip(fields, map(int, raw)))
        if row['tick'] != i or int(interval['tick']) != i or int(interval['frequency']) != 10**9:
            raise ValueError('misaligned phase timing')
        for n in names:
            count, duration = row[n+'_calls'], row[n+'_ns']
            if bool(count) != bool(duration) or duration > int(interval['elapsed']):
                raise ValueError('invalid inclusive duration')
        records.append(row)
    tail = sorted(range(600), key=lambda i: -int(intervals[i]['elapsed']))[:7]
    result = {}
    for n in names:
        count = sum(r[n+'_calls'] for r in records)
        if not count:
            raise ValueError('inactive phase: '+n)
        result[n] = dict(calls=count, mean_ms=round(mean(r[n+'_ns'] for r in records)/1e6, 6),
                         slowest_seven_mean_ms=round(mean(records[i][n+'_ns'] for i in tail)/1e6, 6))
    return result


def physics_summary(sample, observations):
    intervals = list(csv.DictReader(sample.splitlines()))
    table = csv.DictReader(observations.splitlines())
    if table.fieldnames != "tick,contacts_before,contacts_after,bodies,step_ns,step_cpu_ns,thread_ns".split(","):
        raise ValueError("unknown physics schema")
    rows = list(table)
    if len(rows) != 600 or len(intervals) != len(rows):
        raise ValueError("incomplete physics observations")
    bands = {}
    for i, (row, interval) in enumerate(zip(rows, intervals), 1):
        if None in row or not all(v and re.fullmatch("[0-9]+", v) for v in row.values()):
            raise ValueError("invalid physics counters")
        tick, before, after, bodies, wall, cpu, thread = (int(row[k]) for k in table.fieldnames)
        if (tick != i or int(interval["tick"]) != i or int(interval["frequency"]) != 10**9
                or min(bodies,wall,cpu,thread) <= 0 or wall > int(interval["elapsed"]) or cpu > thread):
            raise ValueError("inconsistent physics timing")
        # Fixed strata based on the count entering World.Step, not the measured cost.
        bands.setdefault((before//16)*16, []).append(i-1)
    def stats(indices):
        def avg(k):
            return round(mean(int(rows[i][k]) for i in indices)/1e6, 5)
        times = sorted(int(intervals[i]["elapsed"]) for i in indices)
        return dict(n=len(indices), physics_ms=avg("step_ns"), physics_cpu_ms=avg("step_cpu_ns"),
                    thread_ms=avg("thread_ns"), mean_ms=round(mean(times)/1e6,5),
                    p99_ms=times[math.ceil(len(times)*.99)-1]/1e6 if len(indices)>=100 else None,
                    gc_ms=sum(int(intervals[i]["pause_100ns"]) for i in indices)/10000)
    return dict(total=stats(range(len(rows))), contacts_before=[
                fn(int(row["contacts_before"]) for row in rows) for fn in (min,max)],
                bands={str(k): stats(bands[k]) for k in sorted(bands)},
                cpu_exceeds_wall=sum(int(r["thread_ns"])>int(t["elapsed"]) for r,t in zip(rows,intervals)))


def cgroup_delta(before, after):
    # Whole process window including startup, shared with other tasks in this cgroup.
    fields = ("usage_usec", "nr_periods", "nr_throttled", "throttled_usec")
    def snapshot(raw):
        values = {}
        for line in raw.splitlines():
            key, value = line.split()
            if key in fields:
                if key in values or not value.isdecimal():
                    raise ValueError("invalid CPU counter")
                values[key] = int(value)
        if len(values) != len(fields):
            raise ValueError("missing CPU counter")
        return values
    start, end = snapshot(before), snapshot(after)
    delta = {k: end[k] - start[k] for k in fields}
    if min(delta.values()) < 0:
        raise ValueError("CPU counter reset")
    return delta


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("log", type=Path)
    parser.add_argument("csv", type=Path)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--arm", choices=("minimal", "A", "R", "core-A", "core-R", "medical-A", "medical-R"))
    parser.add_argument("--build", choices=BUILDS, default=BUILDS[1])
    parser.add_argument("--layout", choices=("loose", "stored"))
    parser.add_argument("--callbacks", type=Path)
    parser.add_argument("--bridge", type=Path)
    parser.add_argument("--members", type=Path)
    parser.add_argument("--ra-log",type=Path)
    parser.add_argument("--cgroup-window", nargs=2, type=Path, metavar=("BEFORE", "AFTER"))
    args = parser.parse_args()
    sample = args.csv.read_text(encoding="ascii")
    log = args.log.read_text(errors="replace")
    result = summarize(log, sample, args.arm, args.layout, args.build)
    probe = args.csv.with_name("physics.csv")
    if ("RA_NT_PHYSICS" in log) != probe.exists():
        parser.error("physics probe and recording must be paired")
    if probe.exists():
        if not args.layout or log.splitlines().count("RA_NT_PHYSICS single-world thread-cpu") != 1:
            parser.error("invalid physics run")
        observations = probe.read_text(encoding="ascii")
        result["physics"] = physics_summary(sample, observations)
    phases = args.csv.with_name('phases.csv')
    if ('RA_NT_PHASES' in log) != phases.exists():
        parser.error('phase probe and recording must be paired')
    if phases.exists():
        markers = [line for line in log.splitlines() if 'RA_NT_PHASES' in line]
        if (not probe.exists() or args.arm not in ('medical-A', 'medical-R') or args.callbacks
                or markers not in (['RA_NT_PHASES inclusive-v1'], ['RA_NT_PHASES crew-v1'])
                or (args.arm == 'medical-R' and not args.ra_log)):
            parser.error('invalid phase run')
        phase_data = phases.read_text(encoding='ascii')
        result['phase_mode'] = markers[0].split()[1]
        result['inclusive_phases'] = phase_summary(sample, phase_data, result['phase_mode'])
    if args.layout:
        if args.cgroup_window:
            parser.error("layout uses cpu.stat from the measurement boundaries")
        result["cgroup_sample"] = cgroup_delta(*(
            args.csv.with_name("layout."+part).read_text() for part in ("start","end")))
    if args.cgroup_window:
        result["cgroup_including_startup"] = cgroup_delta(*(p.read_text() for p in args.cgroup_window))
    if args.ra_log:
        if args.arm not in ("core-R", "medical-R"):
            raise ValueError("unexpected RA log")
        diagnostic = args.ra_log.read_text(errors="replace")
        result["constraints"] = constraint_evidence(log,diagnostic)
        if args.build == 'v11541-dev-1000-21':
            result['guard_evidence'] = guard_evidence(diagnostic)
    if ("RA_NT_HOOK" in log) != bool(args.callbacks):
        raise ValueError("callback table and instrumentation must be paired")
    if ("RA_NT_BRIDGE" in log) != bool(args.bridge) or (args.bridge and not args.callbacks):
        raise ValueError("bridge table and instrumentation must be paired")
    if ("RA_NT_MEMBERS" in log) != bool(args.members) or (args.members and not args.bridge):
        raise ValueError("member table and instrumentation must be paired")
    if args.callbacks:
        callbacks = args.callbacks.read_text(encoding="ascii")
        result["callbacks"] = callback_run(log, sample, callbacks)
        if args.bridge:
            bridge = args.bridge.read_text(encoding="ascii")
            result["bridge"] = bridge_run(log, callbacks, bridge, result["most_allocated"]["tick"])
            if args.members:
                members = args.members.read_text(encoding="ascii")
                result["members"] = member_run(log, callbacks, members)
                with args.destination.with_suffix(".members.csv").open("x") as out:
                    out.write(members)
            with args.destination.with_suffix(".bridge.csv").open("x") as out:
                out.write(bridge)
        with args.destination.with_suffix(".callbacks.csv").open("x") as out:
            out.write(callbacks)
    if phases.exists():
        with args.destination.with_suffix('.phases.csv').open('x') as out:
            out.write(phase_data)
    if probe.exists():
        with args.destination.with_suffix(".physics.csv").open("x") as out:
            out.write(observations)
    with args.destination.with_suffix(".csv").open("x") as out:
        out.write(sample)
    with args.destination.with_suffix(".json").open("x") as out:
        json.dump(result,out,indent=2)
        out.write("\n")
    print(result)
