"""Validate completed intervals, retain failures separately, export only numeric samples."""
import argparse
import csv
import json
import math
import re
from pathlib import Path
from statistics import mean, median

FIELDS = "tick interval_ms work_ms live enabled main_bytes gc_pause_ms gen0 gen1 gen2".split()
ORDER = "ABDCBCADCDBADACB"
LIMITS = (16.67, 33.33, 50, 100, 150, 250, 500, 1000)
DATA = Path(__file__).resolve().parents[3] / "docs/bench-data/ra-100-dev12"
COUNTERS = ("wall_s items characters physics_bodies avg_update_ms p99_update_ms max_update_ms "
            "alloc_mb_per_s gc_pause_ms working_set_mb ai_capture_scans_total ai_item_scans_total "
            "dispatch_entries dispatch_dense").split()
SCOPES = "character animation status map ragdoll physics".split()
CREW = "actor health human enemy targets execute".split()
SIDECARS = {"scans": ["tick", "scans", "rules"],
            "crew": ["tick", *CREW, *(k+"_calls" for k in CREW)],
            "alloc": ["tick", *SCOPES, *(k+"_calls" for k in SCOPES)],
            "cpu": ["tick", "thread_cpu_ns"],
            "activity": "tick targets joints contacts touching awake movable probe_ns".split(),
            "world": "tick items physics world".split(),
            "host": "tick thread_cycles thread_cpu_ms process_faults rss_before rss_after".split()}


def read_extra(path, kind, count):
    with path.open(encoding="ascii") as f:
        stream = csv.DictReader(f)
        require(stream.fieldnames == SIDECARS[kind], "unexpected " + kind + " columns")
        rows = list(stream)
    require(len(rows) == count, "missing " + kind + " sample")
    for i, row in enumerate(rows):
        require(None not in row and None not in row.values(), "bad " + kind + " sample")
        for key, text in row.items():
            value = float(text) if key == "thread_cpu_ms" else int(text)
            require(math.isfinite(value) and value >= 0, "invalid " + key)
            row[key] = value
        require(row["tick"] == i+1, "bad sample order")
        if kind == "activity":
            require(row["touching"] <= row["contacts"] and row["movable"] <= row["awake"]
                    and min(row["targets"],row["probe_ns"]) > 0, "impossible activity")
        if kind == "host" and i > 0:
            require(row["rss_before"] == rows[i-1]["rss_after"], "nonadjacent host samples")
    return rows


def process_counts(arm, start, end, parked=None):
    require(arm in ("A", "D", "I") and len(start) == len(end) == 2, "unknown process arm")
    require((parked is not None) == (arm == "I"), "missing or extra parked scan counts")
    if arm == "I":
        require(parked == start == end and min(start) >= 0, "parked path executed")
    elif arm == "A":
        require(not any(start + end), "unexpected AI optimization")
    else:
        require(all(b > a >= 0 for a, b in zip(start, end)), "inactive AI optimization")


def scan_counts(path, frames, meta):
    samples = read_extra(path, "scans", len(frames))
    for key, enabled in (("scans", "BD"), ("rules", "CD")):
        totals = dict.fromkeys("ABCD", 0)
        for sample, frame in zip(samples, frames):
            arm = frame["arm"]
            require(arm in enabled or sample[key] == 0, "inactive path recorded hits")
            totals[arm] += sample[key]
        require(all(totals[k] > 0 for k in enabled), "missing active arm")
        require(sum(totals.values()) + meta["initial_" + key] == meta[key], "counter drift")
    return samples


def allocations(path, frames, enabled, kind="alloc"):
    scopes = CREW if kind == "crew" else SCOPES
    require(enabled == path.is_file(), "missing or extra allocation samples")
    if not enabled:
        return
    data = read_extra(path, kind, len(frames))
    for row, frame in zip(data, frames):
        require(sum(row[k] for k in scopes) <= frame["main_bytes"], "overlapping allocation scopes")
        require(all(not row[k] or row[k+"_calls"] for k in scopes), "allocation without a call")
    require(all(any(row[k+"_calls"] for row in data) for k in scopes), "inactive allocation probe")
    return data


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def read(path):
    with path.open(encoding="ascii", newline="") as stream:
        table = csv.DictReader(stream)
        require(table.fieldnames in (FIELDS, FIELDS + ["arm"]), "unexpected columns")
        rows = list(table)
    require(rows and ("arm" not in rows[0] or len(rows) % 64 == 0), "empty or partial design")
    for i, row in enumerate(rows):
        require(None not in row and None not in row.values(), "ragged row")
        for key in FIELDS:
            value = float(row[key]) if key.endswith("_ms") else int(row[key])
            require(math.isfinite(value) and value >= 0, "invalid " + key)
            row[key] = value
        require(row["tick"] == i+1 and row["interval_ms"] > 0, "missing boundary")
        require(row["work_ms"] <= row["interval_ms"] + .0002, "impossible work duration")
        if "arm" in row:
            require(row["arm"] == ORDER[i//4 % 16], "unbalanced ablation")
    return rows


def export_counters(source, out):
    with source.open(encoding="utf-8-sig") as f:
        reader = csv.DictReader(f)
        tags = "ai_tag_screen_queries_total ai_tag_screen_rejected_total ai_tag_screen_checked_total".split()
        fields = COUNTERS + (tags if any(k in (reader.fieldnames or []) for k in tags) else [])
        rows = [{key:r[key] for key in fields} for r in reader]
    require(rows and all(re.fullmatch(r"\d+(?:\.\d+)?", s) for row in rows for s in row.values()),
            "empty or unexpected diagnostics")
    with out.open("x", newline="", encoding="ascii") as f:
        writer = csv.DictWriter(f, fieldnames=fields, lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)


def export_systems(log, out):
    # Extract only numeric timing data, never the original report or its paths.
    text = log.read_text(encoding="utf-8-sig")
    worst = re.findall(r" worst step subsystem ms: (.*)", text)
    totals = re.findall(r" subsystem timings \(every invocation; nested totals overlap\): (.*)", text)
    require(len(totals) == len(worst) > 0, "missing subsystem timing")
    groups = []
    for index, (peak, total) in enumerate(zip(worst, totals), 1):
        times = dict(re.findall(r"([\w.]+)=(\d+\.\d+)", peak))
        fields = re.findall(r"([\w.]+) calls=(\d+) avg_ms=(\d+\.\d+) max_ms=(\d+\.\d+) "
                            r"thread_allocated_mb=(\d+\.\d+)", total)
        require(len(fields) == len(times) and "World.Step" in times, "incomplete system timings")
        for name, *values in fields:
            groups.append([index, name, *values, times[name]])
    with out.open("x", newline="", encoding="ascii") as f:
        writer = csv.writer(f, lineterminator="\n")
        writer.writerow("window system calls avg_ms max_ms thread_allocated_mb worst_step_ms".split())
        writer.writerows(groups)


def verify_linux_arm(summary, expected):
    """Match the process that actually ran, including both PEP branches and RC builds."""
    if expected.startswith("pep-"):
        revision = expected.removeprefix("pep-")
        require(summary["projectep"] and not summary["lua"] and not summary["build"]
                and re.fullmatch("[0-9a-f]{7,40}", revision)
                and revision == summary["revision"], "unexpected ProjectEP revision or plugin")
    else:
        require(not summary["projectep"] and summary["lua"] and summary["build"] == expected
                and summary["revision"] == "c2f136acb6", "expected RA build did not run")


def read_reader(path, count, order):
    require(order in ("ABBABAAB", "BAABABBA") and count > 0 and count % 64 == 0,
            "invalid reader crossover design")
    with path.open(encoding="ascii", newline="") as f:
        table = csv.DictReader(f)
        require(table.fieldnames == ["tick", "arm", "hits", "fallback"], "invalid reader header")
        rows = list(table)
    require(len(rows) == count, "incomplete reader run")
    for i, row in enumerate(rows):
        require(None not in row and None not in row.values(), "ragged reader data")
        arm = order[i // 8 % 8]
        require(row["arm"] == arm and int(row["tick"]) == i + 1, "invalid reader order")
        fast, slow = int(row["hits"]), int(row["fallback"])
        require(fast >= 0 and slow >= 0, "reader counters reset")
        require(fast > 0 if arm == "B" else fast == slow == 0, "wrong reader activity")
        row.update(tick=i+1, hits=fast, fallback=slow)
    return rows


def export(run, out, *, linux_private=False, expected=None):
    require(not expected or linux_private, "confirm isolated Linux environment")
    log = (run / "log.txt").read_text(encoding="utf8", errors="replace")
    def marker(pattern):
        matches = re.findall("^" + pattern + "$", log, re.M)
        require(len(matches) == 1, "missing or repeated " + pattern)
        return matches[0]
    if linux_private:
        marker(r"EP_AUDIT_HOOK 1\.15\.41\.0")
        marker(r"  Server started")
        if expected:
            require("RA_ABLATION" not in log and "RA_TAG_PAIRS" not in log, "unexpected experimental run")
        else:
            require("RA_ABLATION scans=" in log or "RA_TAG_PAIRS order=" in log, "expected isolated AI lab")
    else:
        marker(r"\[lab\] loopback only")
    marker(r"READY items=5680 chars=324 physics=15615 world=16015")
    marker(r"RA_LEVEL seed=epaudit34 sub=Berilia")
    marker(r"EP_AUDIT_SCENARIO base=8 live=324 enabled=324")
    count, warmup, thread = map(int, marker(r"RA_FIXED ticks=(\d+) warmup=(\d+) thread=(\d+)"))
    marker(f"EP_AUDIT_FINISHED live=324 samples={count}")
    rows = read(run / "ticks.csv.frames")
    with (run / "ticks.csv").open() as f:
        starts = list(csv.DictReader(f))
    require(len(rows) == len(starts) == count, "incomplete capture")
    require(float(starts[0]["elapsed_ms"]) == 0, "nonzero start")
    for i, row in enumerate(rows):
        require(float(starts[i]["work_ms"]) == row["work_ms"], "work mismatch")
        if i+1 < count:
            dt = float(starts[i+1]["elapsed_ms"]) - float(starts[i]["elapsed_ms"])
            require(abs(dt-row["interval_ms"]) < .0002, "interval mismatch")
    channel, revision = marker(r"Barotrauma Dedicated Server (?:\(ProjectEP\) )?1\.15\.41\.0 "
                               r"\((ReleaseWindows|UnstableWindows|ReleaseLinux|UnstableLinux), .*revision ([0-9a-f]+)\)")
    require(channel.endswith("Linux") == linux_private, "wrong capture platform")
    builds = re.findall(r"^\[ReboundGuard\] loaded; .*?build=(v\d+-(?:dev|rc)-\d+-\d+);", log, re.M)
    require(len(builds) <= 1 and "duplicate plugin instance ignored" not in log and
            "compilation failed" not in log.lower(), "plugin load error")
    summary = dict(channel=channel, revision=revision, ticks=count, warmup=warmup, thread=thread,
                   lua="LuaCs running state entered" in log, build=builds[0] if builds else None,
                   projectep="Dedicated Server (ProjectEP)" in log)
    measured_allocations = "RA_ALLOCATIONS " in log
    if measured_allocations:
        crew = marker(r"RA_ALLOCATIONS exclusive=1( crew=1)?")
        require(warmup >= 32, "short allocation warmup")
        summary["allocations"] = "crew" if crew else "alloc"
    for kind in ("crew", "alloc"):
        allocations(run / ("ticks.csv." + kind), rows, summary.get("allocations") == kind, kind)
    if expected and "RA_READER " in log:
        mode, allocated = marker(r"RA_READER mode=(native|reader) reads=100000 bytes=(\d+) cancellation=ok exclusion=ok")
        require(not summary["projectep"], "unexpected reader check")
        summary.update(reader=mode, reader_bytes=int(allocated))
    reader_file = run / "ticks.csv.reader"
    require(("RA_READER_PAIRS " in log) == reader_file.is_file(), "missing or extra reader data")
    if reader_file.is_file():
        require(summary.get("reader") == "reader" and warmup >= 32, "reader startup check missing")
        summary["reader_order"] = marker(r"RA_READER_PAIRS order=(ABBABAAB|BAABABBA)")
        reader_rows = read_reader(reader_file, count, summary["reader_order"])
    tags = run / "ticks.csv.tags"
    activity = (run / "ticks.csv.activity").is_file()
    require(("RA_ACTIVITY enabled" in log) == activity, "unexpected activity capture")
    if activity:
        marker("RA_ACTIVITY enabled")
        require((run / "ticks.csv.world").is_file(), "no matching world counts")
        summary["activity"] = True
        summary["priority_disabled"] = "Disabled LuaCs UpdatePriorityService" in log
    require(("RA_TAG_PAIRS order=" in log) == tags.is_file(), "missing or extra tag data")
    if tags.is_file():
        summary["tag_order"] = marker(r"RA_TAG_PAIRS order=(ABBABAAB|BAABABBA)")
        require("arm" not in rows[0] and warmup >= 32 and summary["lua"] and
                summary["build"] == "v11541-dev-1000-13" and not summary["projectep"],
                "unexpected tag run")
        tag_rows = read_tags(tags, count, summary["tag_order"])
    if "RA_SCAN_PARKED " in log:
        require("RA_SCAN_PROCESS " in log, "missing parked run result")
        summary["parked"] = list(map(int, marker(r"RA_SCAN_PARKED counts=(\d+),(\d+)")))
    if "RA_SCAN_PROCESS " in log:
        require(linux_private and expected == "v11541-dev-1000-20" and count == 512 and warmup == 120
                and not measured_allocations and "RA_READER " not in log and not activity, "wrong process run")
        arm, *values = marker(r"RA_SCAN_PROCESS arm=([ADI]) initial=(\d+),(\d+) final=(\d+),(\d+)")
        start, end = list(map(int, values[:2])), list(map(int, values[2:]))
        process_counts(arm, start, end, summary.get("parked"))
        summary.update(process_arm=arm, scan_start=start, scan_end=end)
    observed = "RA_SCAN_COUNTS " in log
    scan_file = run / "ticks.csv.scans"
    require(observed == scan_file.is_file(), "missing or extra scan counts")
    if observed:
        require(linux_private and not expected and "arm" in rows[0] and not measured_allocations and
                warmup == 120 and count == 640 and "Failed to load plugin" not in log, "wrong scan setup")
        verify_linux_arm(summary, "v11541-dev-1000-20")
        summary["initial_scans"], summary["initial_rules"] = map(int, marker(r"RA_SCAN_COUNTS initial=(\d+),(\d+)"))
    if expected:
        verify_linux_arm(summary, expected)
        require("Failed to load plugin" not in log and "arm" not in rows[0], "invalid plugin or mode")
    if expected or observed:
        require(all(r["live"] == r["enabled"] == 324 for r in rows), "actor count changed")
        world = read_extra(run / "ticks.csv.world", "world", count)
        require(all((r["items"], r["physics"], r["world"]) == (5680, 15615, 16015)
                    for r in world), "world count changed")
        cpu = read_extra(run / "ticks.csv.cpu", "cpu", count)
        require(all(r["thread_cpu_ns"] > 0 for r in cpu), "missing CPU time")
    elif linux_private:
        require(summary["lua"] and revision == "c2f136acb6" and not summary["projectep"] and
                (tags.is_file() or (summary["build"] == "v11541-dev-1000-12" and "arm" in rows[0])),
                "unexpected Linux setup")
    if "arm" in rows[0]:
        a, b = map(int, marker(r"RA_ABLATION scans=(\d+) rules=(\d+)"))
        require(a > 0 and b > 0, "inactive arm")
        summary.update(scans=a, rules=b)
        if observed:
            scan_counts(scan_file, rows, summary)
    end = marker(r"END items=(\d+) chars=(\d+) physics=(\d+) world=(\d+)")
    summary["end"] = dict(zip(("items", "live", "physics", "world"), map(int, end)))
    # Fixed-step warmup can outlast the probe's provisional wall timer.
    # Only RA_FIXED establishes the actual start, including for positive times.
    measured = log.split("\nRA_FIXED ticks=", 1)[1]
    samples = re.findall(r"^SAMPLE ms=([\d.]+) n=(\d+) items=(\d+) chars=(\d+) physics=(\d+) "
                         r"world=(\d+) enabled=(\d+) total=(\d+) rss=(\d+)$", measured, re.M)
    summary["samples"] = []
    for ms, n, *values in samples:
        require(int(n) < count and abs(float(starts[int(n)]["elapsed_ms"])-float(ms)) < .11, "misaligned sample")
        summary["samples"].append([int(n), *map(int, values)])
    require(not out.exists() and not out.with_suffix(".json").exists(), "use a new output")
    with out.open("x", newline="", encoding="ascii") as f:
        writer = csv.DictWriter(f, fieldnames=list(rows[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)
    out.with_suffix(".json").write_text(json.dumps(summary, indent=2) + "\n", encoding="ascii")
    stem = out.name.removesuffix(".frames.csv")
    if reader_file.is_file():
        with out.with_name(stem+".reader.csv").open("x", newline="", encoding="ascii") as f:
            writer = csv.DictWriter(f, fieldnames=list(reader_rows[0]), lineterminator="\n")
            writer.writeheader()
            writer.writerows(reader_rows)
    if tags.is_file():
        with out.with_name(stem+".tags.csv").open("x", newline="", encoding="ascii") as f:
            writer = csv.DictWriter(f, fieldnames=list(tag_rows[0]), lineterminator="\n")
            writer.writeheader()
            writer.writerows(tag_rows)
    if (run / "counters.csv").is_file() and summary["build"] in ("v11541-dev-1000-12","v11541-dev-1000-13"):
        export_counters(run / "counters.csv", out.with_name(stem+".counters.csv"))
    for kind, header in SIDECARS.items():
        file = run / ("ticks.csv." + kind)
        if file.is_file():
            extra = read_extra(file, kind, count)
            with out.with_name(stem+"."+kind+".csv").open("x", newline="", encoding="ascii") as f:
                writer = csv.DictWriter(f, fieldnames=header, lineterminator="\n")
                writer.writeheader()
                writer.writerows(extra)


def read_tags(path, count, order):
    fields = "tick arm queries rejected checked lists scans".split()
    require(order in ("ABBABAAB", "BAABABBA") and count >= 32 and count % 32 == 0,
            "incomplete paired design")
    with path.open(encoding="ascii", newline="") as f:
        reader = csv.DictReader(f)
        require(reader.fieldnames == fields, "unexpected tag columns")
        rows = list(reader)
    require(len(rows) == count, "missing tag sample")
    for i, row in enumerate(rows):
        require(None not in row and None not in row.values(), "ragged tag sample")
        for key in fields:
            if key != "arm":
                require(row[key].isdigit(), "invalid tag counter")
                row[key] = int(row[key])
        require(row["tick"] == i+1 and row["arm"] == order[i//4 % 8], "misaligned tag arm")
        q = row["queries"]
        require(q <= row["lists"] and (row["arm"] == "B" or q == 0), "unexpected tag query")
        tested = row["checked"] + row["rejected"]
        require(tested >= 12*q and (q > 0 or tested == 0), "inconsistent rule totals")
    for i in range(0, count, 16):
        require(any(r["queries"] for r in rows[i:i+16]), "inactive screen")
    return rows


def stats(rows):
    durations = sorted(r["interval_ms"] for r in rows)
    n = len(rows)
    def pct(p):
        return round(durations[math.ceil(p*n)-1], 4)
    worst = max(rows, key=lambda r: r["interval_ms"])
    return dict(ticks=n, seconds=round(sum(durations)/1000, 5), tps=round(1000/mean(durations), 3),
                p50=pct(.5), p95=pct(.95), p99=pct(.99), maximum=durations[-1], worst_tick=worst["tick"],
                worst_pause=worst["gc_pause_ms"], main_B_per_tick=round(mean(r["main_bytes"] for r in rows)),
                gc_ms=round(sum(r["gc_pause_ms"] for r in rows), 3),
                min_live=min(r["live"] for r in rows), min_enabled=min(r["enabled"] for r in rows),
                full_ticks=sum(r["live"] == r["enabled"] == 324 for r in rows),
                **{f"over_{v}": sum(t > v for t in durations) for v in LIMITS})


def reductions(rows):
    for field in ("interval_ms", "main_bytes"):
        for arm in "BCD":
            paired = []
            for i in range(0, len(rows), 16):
                block = rows[i:i+16]
                def cost(a):
                    return sum(r[field] for r in block if r["arm"] == a)
                paired.append(100*(1-cost(arm)/cost("A")))
            print(field, arm, "vs A median reduction %", round(median(paired), 2),
                  "wins", sum(x > 0 for x in paired), "/", len(paired))


def report(directory):
    for path in sorted(directory.glob("*.frames.csv")):
        rows = read(path)
        meta = json.loads(path.with_suffix(".json").read_text())
        require(len(rows) == meta["ticks"] and meta["warmup"] == 120, "setup mismatch")
        print(path.name, meta["revision"], meta["build"], stats(rows))
        if "arm" in rows[0]:
            for arm in "ABCD":
                print(arm, stats([r for r in rows if r["arm"] == arm]))
            reductions(rows)
        elif len(rows) > 1000:
            print("initial", stats(rows[:1000]))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--linux-private", action="store_true", help="operator confirms isolated private Linux AI run")
    parser.add_argument("--expect", help="Linux comparison only: pep-<logged revision> or exact RA build")
    parser.add_argument("--export", nargs=2, type=Path, metavar=("RUN", "OUT.frames.csv"))
    parser.add_argument("--counters", nargs=2, type=Path, metavar=("SOURCE", "OUT.counters.csv"))
    parser.add_argument("--systems", nargs=2, type=Path, metavar=("LOG", "OUT.systems.csv"))
    parser.add_argument("--data", type=Path, default=DATA)
    args = parser.parse_args()
    if args.export:
        export(*args.export, linux_private=args.linux_private, expected=args.expect)
    elif args.counters:
        export_counters(*args.counters)
    elif args.systems:
        export_systems(*args.systems)
    else:
        report(args.data)
