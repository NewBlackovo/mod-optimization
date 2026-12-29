"""Export only numeric data and fixed health flags. A run with warnings is diagnostic only."""
import argparse
import csv
import json
import math
import re
from pathlib import Path
from statistics import mean

def summarize(log, sample):
    def one(pattern):
        matches = re.findall(pattern, log, re.M)
        if len(matches) != 1:
            raise ValueError("missing or duplicate marker: " + pattern)
        return matches[0]

    one(r"^RA_NT complete$")
    one(r"^Barotrauma Dedicated Server 1\.15\.41\.0 .*revision c2f136acb6\)$")
    one(r"^\[ReboundGuard\] loaded; .*build=v11541-dev-1000-20; .*role=server; .*")
    one(r"^  Round started\.$")
    version = one(r"^/// Running Neurotrauma V ([0-9.]+) ///$")
    counts = []
    for step in (0, 600):
        counts.append(list(map(int, one(fr"^RA_NT step={step} humans=16 actors=16 items=(\d+) afflictions=(\d+) nt=1\.0\.0\.0$"))))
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
                gc_pause_ms=sum(x[2] for x in values)/10000)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("log", type=Path)
    parser.add_argument("csv", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    sample = args.csv.read_text(encoding="ascii")
    result = summarize(args.log.read_text(errors="replace"), sample)
    with args.destination.with_suffix(".csv").open("x") as out:
        out.write(sample)
    with args.destination.with_suffix(".json").open("x") as out:
        json.dump(result,out,indent=2)
        out.write("\n")
    print(result)
