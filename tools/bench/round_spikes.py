#!/usr/bin/env python3
"""Reproduce the RA 0.5.10 rounds 10 and 14 study. Python 3.8+, standard library.

Only the original private server session is supported. Export numeric window
aggregates and fixed study labels, never raw log lines, timestamps or context.
Run with python -I tools/bench/round_spikes.py ReboundGuardReports.zip output
"""
import argparse
import math
import re
import statistics
import sys
from collections import defaultdict
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from long_session import annotate, fields, read_archive, require, utc, write


# (load window, final play window, level). Ordinals count metrics data rows from 1.
ROUNDS = {10: (467, 553, "Outpost"), 14: (606, 741, "LocationConnection")}
TIMING = re.compile(r"([\w.]+) calls=(\d+) avg_ms=([\d.]+) max_ms=([\d.]+) thread_allocated_mb=([\d.]+)")
SUBSYSTEMS = {"map": "MapEntity.UpdateAll", "world": "World.Step", "character": "Character.UpdateAll",
              "animation": "Character.UpdateAnimAll", "ragdoll": "Ragdoll.UpdateAll",
              "power": "Powered.UpdatePower", "status": "StatusEffect.UpdateAll"}
CALLBACKS = ("load.round", "load.create_outposts", "outpost.npcs_changed", "dlc.npcs_changed",
             "dlc.refresh_generators", "dlc.refresh_npc_resource", "dlc.enter_economy", "dlc.leave_economy")


def extra_reports(log):
    reports = []
    for line in log:
        msg = line.partition("Z ")[2]
        if msg.startswith("simulation window="):
            reports.append({})
        elif msg.startswith("cleanable item index: installed="):
            require("cleanable" not in reports[-1] and "installed=True" in msg, "cleanable probe mismatch")
            reports[-1]["cleanable"] = fields(msg)
        elif msg.startswith("subsystem timings "):
            require("timings" not in reports[-1], "duplicate subsystem report")
            reports[-1]["timings"] = {k: (int(n), float(avg), float(mx), float(mib))
                                      for k, n, avg, mx, mib in TIMING.findall(msg)}
    return reports


def severe(row):
    return int(float(row["p99_update_ms"]) > 1000 / 60 or row["over50"] > 0)


def triggers(metrics):
    """Compare retrospective coverage to waiting one window before sampling."""
    for focus in (True, False):
        # Never cross round boundaries or reuse a load/startup/first window.
        rows = [r for i, r in enumerate(metrics) if i and (r["round"] in ROUNDS) == focus
                and r["phase"] == metrics[i-1]["phase"] == "play" and r["round"] == metrics[i-1]["round"]]
        by_ordinal = {r["ordinal"]: r for r in rows}
        for threshold in (0, 32, 64, 128):
            for lag in ((0, 1) if threshold else (0,)):
                chosen = []
                for r in rows:
                    source = by_ordinal.get(r["ordinal"] - lag)
                    if source and source["round"] == r["round"] and source["map_alloc_mib"] >= threshold:
                        chosen.append(r)
                missed = [str(r["ordinal"]) for r in rows if severe(r) and r not in chosen]
                yield dict(cohort="10+14" if focus else "other", min_map_mib=threshold, delay_windows=lag,
                           windows=len(chosen), steps=sum(r["steps"] for r in chosen),
                           over16=sum(r["over16"] for r in chosen), over50=sum(r["over50"] for r in chosen),
                           severe=sum(severe(r) for r in chosen), missed_severe_ordinals=" ".join(missed))


def select(archive):
    log, metrics, outpost = read_archive(archive)
    windows = annotate(log, metrics, outpost)
    reports = extra_reports(log)
    steps = [r for r in outpost if r["metric"] == "simulation.step"]
    require(len(windows) == len(reports) == 899 and len(steps) == 900 and
            sum(m["phase"] == "play" for m in metrics) == 882, "unexpected session shape")
    callbacks = defaultdict(dict)
    for r in outpost:
        k = r["metric"]
        if k in CALLBACKS:
            bucket = callbacks[r["utc"]]
            require(k not in bucket, "duplicate callback")
            bucket[k] = r

    selected, calls = [], []
    for m, w, report, step in zip(metrics, windows, reports, steps[1:]):
        require(abs((utc(m["utc"]) - utc(step["utc"])).total_seconds()) < 1, "outpost join mismatch")
        rnd, i = m["round"], m["ordinal"]
        if rnd not in ROUNDS:
            continue
        load, end, level = ROUNDS[rnd]
        require(load <= i <= end and m["level"] == level and m["game"] == "1.15.38.1" and
                m["mod"] == "0.5.10" and m["phase"] == ("load" if i == load else "play"),
                "wrong recording or round boundaries")
        clean = report["cleanable"]
        require(int(m["cleanable_scans_avoided"]) == int(clean["scans_avoided"]), "cleanable join mismatch")
        phase = "first" if i == load + 1 else m["phase"]
        row = dict(round=rnd, ordinal=i, phase=phase, alignment_ms=m["alignment_ms"])
        for k in ("steps", "over16", "over50", "gc_gen0", "gc_gen1", "gc_gen2", "items", "characters",
                  "physics_bodies", "active_body_ops", "constraint_max_contacts_per_island",
                  "unique", "live", "pending_event_lookups", "pending_candidates", "duplicates"):
            row[k] = int(m[k])
        for k in ("wall_s", "sim_per_wall", "avg_update_ms", "p99_update_ms", "max_update_ms",
                  "gap_ms", "max_net_ms", "net_ms_per_s", "alloc_mb_per_s", "gc_pause_ms"):
            row[k] = float(m[k])
        health = w["health"]
        row["worst_gc_delta"] = int(health["worst_step_gc_collection_count_delta"])
        # Log emission is near window end, not an exact monotonic timeline.
        row["worst_start_s"] = None if i == load else (
            (w["end"] - windows[load - 1]["end"]).total_seconds() - float(health["worst_step_age_s"]))
        row["cleanable_lookups"] = int(clean["lookups"])
        ctx = fields(step["context"])
        row["world_active_bodies"] = int(ctx["world_active_bodies"])
        row["station_items"] = m["station_items"]
        for k in ("items", "physics_bodies", "unique"):
            row[k + "_delta"] = None if i == load else row[k] - selected[-1][k]
        row["abs_items_delta"] = None if i == load else abs(row["items_delta"])
        for key, name in SUBSYSTEMS.items():
            n, avg, mx, mib = report["timings"][name]
            require(mib == float(w["alloc"][name]), "subsystem join mismatch")
            if key == "map" and phase != "load":
                require(n == row["steps"], "unexpected map call count")
            if key in ("map", "world", "character"):
                row[key + "_avg_ms"] = avg
                row[key + "_alloc_mib"] = mib
            row[key + "_max_ms"] = mx
            row[key + "_worst_ms"] = float(w["worst"][name])
        row["severe"] = severe(row)
        selected.append(row)
        for k, call in sorted(callbacks[step["utc"]].items()):
            calls.append(dict(round=rnd, ordinal=i, phase=phase, metric=k, calls=int(call["calls"]),
                              total_ms=float(call["total_ms"]), max_ms=float(call["max_ms"])))
    for rnd, (load, end, _) in ROUNDS.items():
        require([r["ordinal"] for r in selected if r["round"] == rnd] == list(range(load, end + 1)),
                "incomplete round")
    return selected, calls, list(triggers(metrics))


def ranks(xs):
    """One-based midranks for ties."""
    order = sorted(range(len(xs)), key=xs.__getitem__)
    result = [None] * len(xs)
    i = 0
    while i < len(order):
        j = i + 1
        while j < len(order) and xs[order[j]] == xs[order[i]]:
            j += 1
        for idx in order[i:j]:
            result[idx] = (i + j + 1) / 2
        i = j
    return result


def spearman(xs, ys):
    x, y = ranks(xs), ranks(ys)
    mid = (len(x) + 1) / 2
    den = math.sqrt(sum((a - mid)**2 for a in x) * sum((b - mid)**2 for b in y))
    return sum((a - mid) * (b - mid) for a, b in zip(x, y)) / den if den else None


def changes(values):
    return [b - a for a, b in zip(values, values[1:])]


def associations(rows):
    x = [r["map_alloc_mib"] for r in rows]
    for key in ("cleanable_lookups", "items", "abs_items_delta", "characters", "active_body_ops",
                "physics_bodies", "world_active_bodies", "world_alloc_mib", "unique", "unique_delta",
                "live", "pending_event_lookups", "pending_candidates", "net_ms_per_s", "gc_pause_ms",
                "p99_update_ms", "over16"):
        y = [r[key] for r in rows]
        yield dict(round=rows[0]["round"], windows=len(rows), versus_map_alloc_mib=key,
                   rho=spearman(x, y), diff_rho=spearman(changes(x), changes(y)))


def summary(label, rows):
    ordinals = [r["ordinal"] for r in rows]
    span = "%d-%d" % (ordinals[0], ordinals[-1]) if len(rows) == 1 + ordinals[-1] - ordinals[0] else ""
    result = dict(round=rows[0]["round"], group=label, contiguous_span=span, windows=len(rows))
    for k in ("severe", "wall_s", "steps", "over16", "over50", "items_delta", "unique_delta"):
        result[k + "_sum"] = sum(r[k] for r in rows)
    for k in ("p99_update_ms", "map_alloc_mib", "world_alloc_mib", "cleanable_lookups", "items",
              "characters", "active_body_ops", "world_active_bodies", "pending_event_lookups",
              "pending_candidates", "live", "net_ms_per_s", "gc_pause_ms"):
        result[k + "_median"] = statistics.median(r[k] for r in rows)
    for k in ("max_update_ms", "map_max_ms", "world_max_ms", "max_net_ms", "gap_ms"):
        result["peak_" + k] = max(r[k] for r in rows)
    return result


def groups(rows):
    # Join severe windows across at most one intervening non-severe window.
    clusters = []
    for i, r in enumerate(rows):
        if r["severe"]:
            if clusters and i - clusters[-1][1] <= 2:
                clusters[-1][1] = i
            else:
                clusters.append([i, i])
    start, end = max(clusters, key=lambda c: c[1] - c[0])
    length = end - start + 1
    require(start >= length and end + length < len(rows), "cannot form equal-length controls")
    yield summary("eligible", rows)
    yield summary("before", rows[start-length:start])
    yield summary("cluster", rows[start:end+1])
    yield summary("after", rows[end+1:end+1+length])
    yield summary("outside_all_clusters",
                  [r for i, r in enumerate(rows) if all(i < lo or i > hi for lo, hi in clusters)])
    for threshold in (32, 64, 128):
        yield summary("map_mib_ge_" + str(threshold), [r for r in rows if r["map_alloc_mib"] >= threshold])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    selected, calls, coverage = select(args.archive)
    summaries, correlations = [], []
    for rnd in ROUNDS:
        rows = [r for r in selected if r["round"] == rnd and r["phase"] == "play"]
        summaries.extend(groups(rows))
        correlations.extend(associations(rows))
    args.output.mkdir(parents=True, exist_ok=True)
    for name, records in (("windows", selected), ("groups", summaries),
                          ("associations", correlations), ("callbacks", calls), ("coverage", coverage)):
        write(args.output / (name + ".csv"), records)


if __name__ == "__main__":
    main()
