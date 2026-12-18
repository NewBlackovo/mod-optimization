#!/usr/bin/env python3
"""Summarize stress.sh A/B output.

Usage: python3 -I stress_summary.py OUT.json DIR [DIR ...]
Each DIR is one scenario (stress.sh OUT_DIR) holding run<N>_<profile>.csv and .measure_start.
Only metrics windows that start after the run's measure_start mark (scenario spawned and
settled) are used. Per run the windows are averaged; the scenario value is the mean of the run
means, with the min/max of the run means as spread. "stall_windows" counts windows whose
slowest tick was >= 100 ms (a freeze players notice).
"""
import csv
import datetime
import glob
import json
import os
import statistics
import sys

METRICS = ["avg_update_ms", "p50_update_ms", "p95_update_ms", "p99_update_ms", "max_update_ms",
           "alloc_mb_per_s", "gc_gen0", "gc_pause_ms", "sim_per_wall", "updates_per_s",
           "characters", "items", "physics_bodies", "avg_net_ms", "p99_net_ms", "max_net_ms", "net_ms_per_s"]
COUNTERS = ["event_index_lookups", "event_index_max_unique", "container_target_builds_skipped",
            "container_effect_checks", "gc_paced", "lua_signal_events_skipped", "nearby_avoided_item_visits"]


def rows(path):
    out, header = [], None
    with open(path, newline="") as f:
        for values in csv.reader(f):
            if not values:
                continue
            if values[0] == "utc":
                header = values
                continue
            if header:
                out.append(dict(zip(header, values)))
    return out


def stamp(text):
    return datetime.datetime.fromisoformat(text.replace("Z", "+00:00")[:26] + "+00:00").timestamp()


def scenario(directory):
    runs = {}
    for path in sorted(glob.glob(os.path.join(directory, "run*_*.csv"))):
        tag = os.path.basename(path)[:-4]
        profile = tag.split("_", 1)[1]
        mark = os.path.join(directory, tag + ".measure_start")
        start = float(open(mark).read().strip()) if os.path.exists(mark) else 0
        # A window's utc is its end; keep windows that began after the mark.
        windows = [r for r in rows(path) if float(r.get("wall_s", 0)) >= 9 and stamp(r["utc"]) - float(r["wall_s"]) >= start - 1]
        if not windows:
            continue
        run = {m: statistics.fmean(float(w[m]) for w in windows if w.get(m)) for m in METRICS if any(w.get(m) for w in windows)}
        run["windows"] = len(windows)
        run["stall_windows"] = sum(1 for w in windows if float(w["max_update_ms"]) >= 100)
        run["worst_tick_ms"] = max(float(w["max_update_ms"]) for w in windows)
        for c in COUNTERS:
            vals = [float(w[c]) for w in windows if w.get(c)]
            if vals:
                run[c] = statistics.fmean(vals)
        runs.setdefault(profile, []).append(run)
    result = {}
    for profile, items in runs.items():
        keys = sorted({k for r in items for k in r})
        agg = {"runs": len(items)}
        for k in keys:
            vals = [r[k] for r in items if k in r]
            if k in ("windows", "stall_windows"):
                agg[k] = sum(vals)
            elif k == "worst_tick_ms":
                agg[k] = max(vals)
            else:
                agg[k] = statistics.fmean(vals)
                agg[k + "_min"], agg[k + "_max"] = min(vals), max(vals)
        result[profile] = agg
    return result


def main():
    out, dirs = sys.argv[1], sys.argv[2:]
    summary = {}
    for d in dirs:
        name = os.path.basename(os.path.normpath(d)).split("_", 1)[-1]
        gc = open(os.path.join(d, "gcprofile")).read().strip() if os.path.exists(os.path.join(d, "gcprofile")) else "?"
        summary[name] = {"gc_profile": gc, **scenario(d)}
        base, opt = summary[name].get("baseline"), summary[name].get("optimized")
        print(f"== {name} (gc={gc}) runs base={base and base['runs']} opt={opt and opt['runs']}")
        if not (base and opt):
            continue
        for m in ["avg_update_ms", "p95_update_ms", "p99_update_ms", "max_update_ms", "alloc_mb_per_s", "gc_pause_ms", "sim_per_wall"]:
            if m in base and m in opt:
                b, o = base[m], opt[m]
                ch = (o - b) / b * 100 if b else 0.0
                print(f"  {m:<16}{b:>10.2f} [{base[m + '_min']:.2f}-{base[m + '_max']:.2f}]{o:>10.2f} [{opt[m + '_min']:.2f}-{opt[m + '_max']:.2f}]{ch:>8.1f}%")
        print(f"  stall windows (>=100 ms): {base['stall_windows']}/{base['windows']} -> {opt['stall_windows']}/{opt['windows']}; worst tick {base['worst_tick_ms']:.0f} -> {opt['worst_tick_ms']:.0f} ms")
        print(f"  scene: characters {base.get('characters', 0):.0f}/{opt.get('characters', 0):.0f} items {base.get('items', 0):.0f}/{opt.get('items', 0):.0f}")
    json.dump(summary, open(out, "w"), indent=1)
    print("wrote", out)


if __name__ == "__main__":
    main()
