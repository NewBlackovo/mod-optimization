#!/usr/bin/env python3
"""Summarize bench.sh output: per-profile means of the metrics CSV windows.

Usage: python3 -I summarize.py BENCH_DIR [--json OUT.json]
Skips each run's first window (round start / content load) and windows shorter than 9 s.
"""
import csv
import glob
import json
import os
import statistics
import sys

METRICS = ["avg_update_ms", "p50_update_ms", "p95_update_ms", "p99_update_ms", "max_update_ms",
           "alloc_mb_per_s", "gc_gen0", "gc_gen1", "gc_gen2", "gc_pause_ms", "updates_per_s"]


def rows(path):
    with open(path, newline="") as f:
        lines = [l for l in f.read().splitlines() if l]
    out, header = [], None
    for line in lines:
        values = next(csv.reader([line]))
        if values[0] == "utc":
            header = values
            continue
        if header:
            out.append(dict(zip(header, values)))
    return out


def main():
    bench = sys.argv[1]
    per_profile = {}
    for path in sorted(glob.glob(os.path.join(bench, "run*_*.csv"))):
        profile = os.path.basename(path).split("_", 1)[1].rsplit(".", 1)[0]
        windows = [r for r in rows(path) if float(r.get("wall_s", 0)) >= 9][1:]
        per_profile.setdefault(profile, []).extend(windows)
    summary = {}
    for profile, windows in per_profile.items():
        s = {"windows": len(windows)}
        for m in METRICS:
            vals = [float(w[m]) for w in windows if m in w]
            if vals:
                s[m] = statistics.fmean(vals)
                s[m + "_sd"] = statistics.pstdev(vals)
        for key in sorted({k for w in windows for k in w}):
            if key.startswith(("lua_", "nearby_", "collider_", "container_", "position_", "active_body", "voltage_", "constraint_")):
                s[key] = statistics.fmean(float(w[key]) for w in windows if key in w)
        for key in ("items", "characters", "hulls", "gaps", "physics_bodies"):
            vals = [float(w[key]) for w in windows if key in w]
            if vals:
                s[key] = statistics.fmean(vals)
        summary[profile] = s
    base, opt = summary.get("baseline"), summary.get("optimized")
    print(f"{'metric':<22}{'baseline':>14}{'optimized':>14}{'change':>10}")
    for m in METRICS:
        if base and opt and m in base and m in opt:
            change = (opt[m] - base[m]) / base[m] * 100 if base[m] else 0.0
            print(f"{m:<22}{base[m]:>14.3f}{opt[m]:>14.3f}{change:>9.1f}%")
    for profile, s in summary.items():
        print(profile, {k: round(v, 2) for k, v in s.items() if not k.endswith("_sd") and k not in METRICS})
    if "--json" in sys.argv:
        with open(sys.argv[sys.argv.index("--json") + 1], "w") as f:
            json.dump(summary, f, indent=2)


if __name__ == "__main__":
    main()
