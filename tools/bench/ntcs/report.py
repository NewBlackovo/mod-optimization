"""Export only numeric data and fixed health flags. A run with warnings is diagnostic only."""
import argparse
import csv
import json
import math
import re
from pathlib import Path
from statistics import mean

def summarize(log, sample, arm=None):
    def one(pattern):
        matches = re.findall(pattern, log, re.M)
        if len(matches) != 1:
            raise ValueError("missing or duplicate marker: " + pattern)
        return matches[0]

    one(r"^RA_NT complete$")
    one(r"^Barotrauma Dedicated Server 1\.15\.41\.0 .*revision c2f136acb6\)$")
    if arm not in (None, "minimal", "A", "R"):
        raise ValueError("unknown arm")
    ra = re.findall(r"^\[ReboundGuard\] loaded; .*", log, re.M)
    if len(ra) != int(arm in (None, "R")):
        raise ValueError("RA arm mismatch")
    if ra:
        one(r"^\[ReboundGuard\] loaded; .*build=v11541-dev-1000-20; .*role=server; .*")
    extra = {}
    if arm:
        one(r"^\[SV\] \[Lua\] - Run LocalMods/3849182288/Lua/Autorun/init\.lua$")
        probes = {}
        for point in ("init", "round", "delayed"):
            old, new = one(fr"^\[SV\] \[Lua\] RA_NT_API point={point} legacy=(true|false) current=(true|false)$")
            probes[point] = dict(legacy=old == "true", current=new == "true")
        extra.update(arm=arm, api=probes)
    elif "RA_NT_API" in log:
        raise ValueError("specify probe arm")
    if arm not in ("A","R") and ("RA_NT_FILL" in log or "RA_NT_SUPPLIES" in log):
        raise ValueError("unexpected load")
    one(r"^  Round started\.$")
    version = one(r"^/// Running Neurotrauma V ([0-9.]+) ///$")
    counts = []
    for step in (0, 600):
        counts.append(list(map(int, one(fr"^RA_NT step={step} humans=16 actors=16 items=(\d+) afflictions=(\d+) nt=1\.0\.0\.0$"))))
    if arm in ("A", "R"):
        settled, *sizes = one(r"^RA_NT_FILL (?:settled=(120) )?before=(\d+) added=(\d+) after=(\d+)$")
        before, added, after = map(int, sizes)
        low, high = map(int, one(r"^RA_NT_SUPPLIES min=(\d+) max=(\d+)$"))
        if before + added != 8192 or not added or any(not low <= n <= high for n, _ in counts):
            raise ValueError("invalid inventory markers")
        extra.update(settle_steps=int(settled or 0), before=before, added=added, after=after, minimum=low, maximum_items=high,
                     fixed_inventory=after == low == high == 8192)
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


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("log", type=Path)
    parser.add_argument("csv", type=Path)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--arm", choices=("minimal", "A", "R"))
    args = parser.parse_args()
    sample = args.csv.read_text(encoding="ascii")
    result = summarize(args.log.read_text(errors="replace"), sample, args.arm)
    with args.destination.with_suffix(".csv").open("x") as out:
        out.write(sample)
    with args.destination.with_suffix(".json").open("x") as out:
        json.dump(result,out,indent=2)
        out.write("\n")
    print(result)
