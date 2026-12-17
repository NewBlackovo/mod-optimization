#!/usr/bin/env python3
"""Aggregate one RA dedicated server session. Python 3.8+, standard library.

Requires detailed diagnostics/profiling, both event indexes, NetworkIntegrity
and OutpostDiagnostics. Fail on ambiguous joins. Do not extract the archive or
export timestamps, raw contexts, package names, player IDs, slots or seeds.
"""
import argparse
import bisect
import csv
import datetime
import re
import statistics
import zipfile
from collections import defaultdict
from pathlib import Path


def require(condition, message):
    if not condition:
        raise ValueError(message)


def utc(line):
    # .NET "o" UTC format has one more fractional digit than datetime.
    return datetime.datetime.strptime(line[:26], "%Y-%m-%dT%H:%M:%S.%f")


def records(lines):
    header = None
    for row in csv.reader(lines):
        if not row:
            continue
        if row[0] == "utc":  # MetricsCsv can repeat/change its header.
            header = row
            continue
        require(header and len(row) == len(header), "incomplete CSV")
        yield dict(zip(header, row))


def read_archive(path):
    with zipfile.ZipFile(path) as z:
        names = z.namelist()
        roots = [n[:-12] for n in names if n.endswith("_metrics.csv")]
        require(len(roots) == 1 and len(set(names)) == len(names), "supply exactly one session")
        log, metrics, outpost = (z.read(roots[0] + suffix).decode("utf-8-sig").splitlines()
                                 for suffix in (".log", "_metrics.csv", "_outpost.csv"))
    return log, list(records(metrics)), list(records(outpost))


def fields(line):
    return dict(re.findall(r"(\w+)=([\d.]+)", line))


def log_windows(log):
    """Window reports are contiguous, but their individual log times can differ."""
    windows = []
    for line in log:
        msg = line.partition("Z ")[2]
        if msg.startswith("simulation window="):
            windows.append({"end": utc(line)})
        elif msg.startswith("step health: "):
            windows[-1]["health"] = fields(msg)
        elif msg.startswith("subsystem timings "):
            windows[-1]["alloc"] = dict(re.findall(
                r"([\w.]+) calls=[^;]+?thread_allocated_mb=([\d.]+)", msg))
        elif msg.startswith("worst step subsystem ms: "):
            windows[-1]["worst"] = dict(re.findall(r"([\w.]+)=([\d.]+)", msg))
        elif msg.startswith("pending entity event index: installed;"):
            windows[-1]["pending"] = fields(msg)
        elif msg.startswith("position interval shortcut: installed;") or msg.startswith("position interval shortcut: installed="):
            windows[-1]["interval"] = fields(msg)
        elif msg.startswith("NetworkIntegrity cursor="):
            windows[-1]["selection"] = fields(msg)
        elif msg.startswith("server input backlog: "):
            windows[-1]["trim"] = int(fields(msg)["vanilla_trim_events"])
    return windows


def annotate(log, metrics, outpost):
    steps = [r for r in outpost if r["metric"] == "simulation.step"]
    ends = [utc(s["utc"]) for s in steps]
    starts = {r["utc"] for r in outpost if r["metric"] == "load.round"}
    windows = log_windows(log)
    require(len(metrics) == len(windows) > 0 and ends == sorted(ends), "missing or unordered windows")
    previous = -1
    for ordinal, (m, w) in enumerate(zip(metrics, windows), 1):
        end = utc(m["utc"])
        require(m["role"] == "server" and abs((end-w["end"]).total_seconds()) < 1,
                "log and metrics do not match")
        health, pending = w["health"], w["pending"]
        require(int(health["measured_steps"]) == round(float(m["wall_s"])*float(m["updates_per_s"]))
                and int(pending["lookups"]) == int(m["pending_event_lookups"]), "window counters disagree")
        left = bisect.bisect_left(ends, end - datetime.timedelta(seconds=1))
        right = bisect.bisect_right(ends, end + datetime.timedelta(seconds=1))
        require(left > previous and right == left+1, "missing or ambiguous outpost window")
        previous = left
        step = steps[left]
        context = dict(pair.split("=", 1) for pair in step["context"].split(";") if "=" in pair)
        require(context["rg"] == m["mod"] and context["game"] == m["game"], "version mismatch")
        level, owner = context["level"], context.get("ownership", "unknown")
        require(level in ("Outpost", "LocationConnection") and owner in ("False", "True", "unknown"),
                "unexpected level or ownership value")
        phase = "load" if step["utc"] in starts else "startup" if ordinal == 1 else "play"
        m.update(round=int(step["round_starts"]), level=level, owner=owner, phase=phase, ordinal=ordinal,
                 alignment_ms=abs((ends[left]-end).total_seconds())*1000,
                 steps=int(health["measured_steps"]), over16=int(health["steps_over_16_667ms"]),
                 over50=int(health["steps_over_50ms"]), gap_ms=float(health["max_outside_update_gap_ms"]),
                 unique=int(context["unique_network_events"]), live=int(context["pending_network_events"]),
                 net_alloc_mib_s=float(w["alloc"]["GameServer.Update"])/float(m["wall_s"]),
                 world_worst_ms=float(w["worst"]["World.Step"]),
                 map_worst_ms=float(w["worst"]["MapEntity.UpdateAll"]),
                 map_alloc_mib=float(w["alloc"]["MapEntity.UpdateAll"]),
                 pending_candidates=int(pending["candidates"]), duplicates=int(pending["duplicates"]),
                 cleanups_run=int(pending["cleanups_run"]), trims=w["trim"])
        if "interval" in w:
            require(int(w["interval"]["shortcuts"]) == int(m["position_interval_shortcuts"]),
                    "position counters disagree")
            m["position_interval_computed"] = int(w["interval"]["computed"])
        for k in ("station_items", "station_workstations", "resident_population"):
            value = context.get(k, "")
            m[k] = int(value) if level == "Outpost" and value.isdigit() else None
    return windows


def summary(key, rows):
    def values(field):
        return [float(r[field]) for r in rows]

    result = dict(zip(("round", "level", "start_owned", "phase"), key))
    result.update(windows=len(rows), wall_s=sum(values("wall_s")),
                  below_099=sum(x < .99 for x in values("sim_per_wall")))
    for k in ("sim_per_wall", "avg_update_ms", "p99_update_ms", "avg_net_ms", "p99_net_ms",
              "net_ms_per_s", "alloc_mb_per_s", "net_alloc_mib_s", "gc_pause_ms"):
        result[k+"_median"] = statistics.median(values(k))
    for k in ("max_update_ms", "max_net_ms", "p99_update_ms", "gap_ms", "unique", "live"):
        result["peak_"+k] = max(values(k))
    # SubsystemProfiler includes pre-round activity on its first report.
    if result["phase"] != "play":
        result["net_alloc_mib_s_median"] = ""
    for k in ("station_items", "station_workstations", "resident_population"):
        samples = [r[k] for r in rows if r[k] is not None]
        result[k+"_min"] = min(samples, default="")
        result[k+"_max"] = max(samples, default="")
    for k in ("steps", "over16", "over50", "input_backlog_vanilla_discarded",
              "pending_event_lookups", "pending_candidates"):
        result[k] = sum(int(r[k]) for r in rows)
    return result


def network(log, rows, windows):
    # 0.5.10 rank columns are cumulative. Report last observations and check
    # whether each direct increment matches the window's duplicate count.
    last = windows[-1]
    result = {k: sum(int(r[k]) for r in rows) for k in (
        "event_index_lookups", "event_index_candidates", "pending_event_lookups",
        "pending_candidates", "duplicates", "cleanups_run", "pending_event_cleanups_skipped",
        "trims", "input_backlog_vanilla_discarded", "position_queue_checks",
        "position_queue_indexed_checks", "constraint_parallel_calls", "ordered_solver_parallel_calls",
        "nearby_queries")}
    result["peak_max_unique"] = max(int(m["event_index_max_unique"]) for m in rows)
    result["max_alignment_ms"] = max(m["alignment_ms"] for m in rows)
    for k in ("direct", "shadow", "rejected", "external_edits"):
        result[k+"_last"] = int(last["pending"][k])
    for k in ("starts", "halfCrossings", "fallback", "copies"):
        result[k+"_last"] = int(last["selection"][k])
    result["direct_matches_cumulative_duplicates"] = int(all(
        int(w["pending"]["direct"]) - (int(windows[i-1]["pending"]["direct"]) if i else 0)
        == rows[i]["duplicates"] for i, w in enumerate(windows)))
    echo = [line for line in log if line.startswith("t=") and " risk=" in line]
    result["ring_rows"] = len(echo)
    result["ring_mid_rows"] = sum(" mid=True " in line for line in echo)
    result["ring_risk_rows"] = sum(not line.endswith(" risk=-") for line in echo)
    result["last_risk_reports"] = sum(line.startswith("last risk ") for line in log)
    result["observer_failure_reports"] = sum("observerFailed=True" in line for line in log)
    return result


def write(path, records):
    with path.open("w", encoding="utf-8", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=records[0], lineterminator="\n")
        writer.writeheader()
        for row in records:
            writer.writerow({k: round(v, 4) if isinstance(v, float) else v for k, v in row.items()})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    log, metrics, outpost = read_archive(args.archive)
    windows = annotate(log, metrics, outpost)
    groups = defaultdict(list)
    for m in metrics:
        groups[m["round"], m["level"], m["owner"], m["phase"]].append(m)
        groups["all", "all", "all", m["phase"]].append(m)
    rounds = [summary(key, rows) for key, rows in groups.items()]
    counters = network(log, metrics, windows)
    args.output.mkdir(parents=True, exist_ok=True)
    write(args.output/"rounds.csv", rounds)
    write(args.output/"network.csv", [counters])
    # No timestamps, IDs, or identifying fields. Windows spanning a load
    # stay separate even when the station context persists after departure.
    play = [m for m in metrics if m["phase"] == "play"]
    peaks = [m for m in play if float(m["max_net_ms"]) > 50 or float(m["max_update_ms"]) > 50
             or float(m["p99_update_ms"]) > 16.667 or m["gap_ms"] > 100]
    keys = ("ordinal", "round", "level", "steps", "over16", "over50", "max_update_ms", "p99_update_ms",
            "world_worst_ms", "map_worst_ms", "map_alloc_mib", "max_net_ms", "gap_ms", "gc_pause_ms",
            "unique", "live", "pending_candidates", "position_interval_shortcuts")
    if peaks:
        samples = []
        for m in peaks:
            sample = {k: float(m[k]) for k in keys if k != "level"}
            sample["level"] = m["level"]
            for k in ("ordinal", "round", "steps", "over16", "over50", "unique", "live",
                      "pending_candidates", "position_interval_shortcuts"):
                sample[k] = int(m[k])
            samples.append(sample)
        write(args.output/"play-peaks.csv", samples)
    if play and all("position_interval_computed" in m for m in play):
        hits = sum(int(m["position_interval_shortcuts"]) for m in play)
        work = sum(m["position_interval_computed"] for m in play)
        print("position play:", hits, "shortcuts", work, "computed", hits/sum(float(m["wall_s"]) for m in play), "shortcuts/s")
    print("metrics windows:", len(metrics), "outpost windows:",
          sum(r["metric"] == "simulation.step" for r in outpost),
          "timer faults:", sum(int(r["faults"]) for r in outpost))
    for r in outpost:
        if r["metric"] in ("load.round", "dlc.load_outpost", "dlc.spawn_residents"):
            print("round", int(r["round_starts"]), r["metric"], float(r["total_ms"]), "ms")
    for m in metrics:
        if m["phase"] == "play" and (float(m["max_net_ms"]) > 200 or float(m["max_update_ms"]) > 90
                                    or float(m["p99_update_ms"]) > 30):
            print("peak", m["ordinal"], "round", m["round"], {k: float(m[k]) for k in (
                "max_net_ms", "max_update_ms", "gap_ms", "gc_pause_ms", "world_worst_ms",
                "map_worst_ms", "map_alloc_mib")})


if __name__ == "__main__":
    main()
