#!/usr/bin/env python3
"""Summarize one or compare two private loopback directories without exporting raw traces."""
import argparse
import csv
import math
import re
from bisect import bisect_left
from datetime import datetime, timedelta
from pathlib import Path


def utc(value):
    # .NET "o" has 7 fractional digits, datetime on Python 3.8 accepts 6.
    text = re.sub(r"(\.\d{6})\d+", r"\1", value).replace("Z", "+00:00")
    stamp = datetime.fromisoformat(text)
    if stamp.tzinfo is None:
        raise ValueError("expected an explicit UTC offset")
    return stamp


def number(x):
    if x in (None, ""):
        return None
    value = float(x)
    if not math.isfinite(value):
        raise ValueError("non-finite measurement")
    return value


def metrics(path):
    header = None
    with path.open(newline="", encoding="utf-8-sig") as handle:
        for row in csv.reader(handle):
            if not row:
                continue
            if row[0] == "utc":  # RA can repeat the header when the active counters change.
                header = row
                continue
            if not header or len(row) != len(header):
                raise ValueError("invalid metrics row")
            record = dict(zip(header, row))
            if record["role"] != "server":
                raise ValueError("expected server metrics")
            record["end"] = utc(record["utc"])
            record["start"] = record["end"] - timedelta(seconds=float(record["wall_s"]))
            yield record


def anchors(folder):
    marker = folder / "rounds.csv"
    if marker.is_file():
        with marker.open(newline="", encoding="utf-8-sig") as handle:
            for row in csv.DictReader(handle):
                yield int(row["round"]), int(row["bots"]), utc(row["start"]), utc(row["end"])
    else:
        # Also accept a completed single-round loopback directory.
        data = (folder / "period.txt").read_text(encoding="ascii").splitlines()
        yield 1, int(data[2]), utc(data[0]), utc(data[1])


def read_log(path):
    stamps, records, build = [], [], ""
    if path.is_file():
        with path.open(encoding="utf-8-sig", errors="replace") as handle:
            for line in handle:
                if " loaded; version=" in line:
                    match = re.search(r"; build=([a-zA-Z0-9._-]+);", line)
                    if match:
                        build = match[1]
                if " memory: managed_live_mb=" in line:
                    stamps.append(utc(line.split(" ", 1)[0]))
                    records.append(dict(re.findall(r"(\w+_mb)=([0-9.]+)", line)))
    return stamps, records, build


def read_rounds(folder, label):
    paths = list(folder.glob("*_metrics.csv"))
    if len(paths) != 1:
        raise ValueError("expected exactly one metrics file per process")
    data = list(metrics(paths[0]))
    log = paths[0].with_name(paths[0].name[:-len("_metrics.csv")] + ".log")
    times, lines, build = read_log(log)
    if not data or any(a["end"] >= b["end"] for a, b in zip(data, data[1:])):
        raise ValueError("expected nonempty strictly ordered windows")
    # Use the same rounded memory log snapshot in both builds when available.
    # Do not align by ordinal: dropped diagnostics must not shift later windows.
    for row in data:
        start = bisect_left(times, row["end"] - timedelta(seconds=1))
        stop = bisect_left(times, row["end"] + timedelta(milliseconds=100))
        logrow = lines[start] if stop == start + 1 else {}
        for key, name, fallback in (("managed", "managed_live_mb", "ret_managed_mb"),
                                    ("heap", "last_gc_heap_mb", "ret_heap_mb"),
                                    ("fragmented", "fragmented_mb", "ret_fragmented_mb")):
            row[key] = number(logrow.get(name, row.get(fallback)))
        row["source"] = "log" if logrow else ("metrics" if row["managed"] is not None else "missing")

    last_end = None
    result = []
    for index, bots, start, end in anchors(folder):
        if (index != len(result) + 1 or start >= end or bots < 1 or bots > 32 or
                (last_end is not None and last_end > start)):
            raise ValueError("invalid or overlapping round markers")
        last_end = end
        points = [row for row in data if start <= row["end"] <= end]
        # End-point measurements may use a partially overlapping first window.
        # GC and allocation summaries require a complete window.
        full = [row for row in points if row["start"] >= start]
        recent = points[-1] if points else {}
        with_gc = [row for row in full if int(row["gc_gen2"]) > 0]
        lows = [row["managed"] for row in with_gc if row["managed"] is not None]
        seconds = sum(float(row["wall_s"]) for row in full)
        allocations = sum(float(row["alloc_mb_per_s"]) * float(row["wall_s"]) for row in full)
        steps = sum(round(float(row["updates_per_s"]) * float(row["wall_s"])) for row in full)
        unique_lookups = sum(int(row["event_index_lookups"]) for row in full) if full and all(
            "event_index_lookups" in row for row in full) else None
        result.append(dict(run=label, build=build, round=index, bots=bots, seconds=(end-start).total_seconds(),
                           endpoints=len(points), complete_windows=len(full), gen2_windows=len(with_gc),
                           gen2_measured_windows=len(lows), managed_gen2_low_mib=min(lows, default=None),
                           managed_last_mib=recent.get("managed"), working_set_last_mib=number(recent.get("working_set_mb")),
                           heap_last_mib=recent.get("heap"), fragmented_last_mib=recent.get("fragmented"),
                           alloc_mib_per_s=allocations/seconds if seconds else None,
                           updates_per_s=steps/seconds if seconds else None,
                           process_alloc_mib_per_update=allocations/steps if steps else None,
                           event_index_lookups=unique_lookups,
                           source=recent.get("source", "none"), ret_round=number(recent.get("ret_round")),
                           ret_old_total=number(recent.get("ret_old_total")),
                           ret_old_alive=number(recent.get("ret_old_alive")),
                           ret_old_after_gen2=number(recent.get("ret_old_after_gen2")),
                           ret_old_level_after_gen2=number(recent.get("ret_old_level_after_gen2")),
                           ret_old_character_after_gen2=number(recent.get("ret_old_character_after_gen2")),
                           ret_old_item_after_gen2=number(recent.get("ret_old_item_after_gen2")),
                           ret_old_body_after_gen2=number(recent.get("ret_old_body_after_gen2")),
                           ret_old_alive_after_gen2=number(recent.get("ret_old_alive_after_gen2"))))
    if not result:
        raise ValueError("no completed round markers")
    return result


FIELDS = ("managed_gen2_low_mib", "managed_last_mib", "working_set_last_mib", "heap_last_mib",
          "fragmented_last_mib", "alloc_mib_per_s", "process_alloc_mib_per_update")


def paired(base, trial):
    if len(base) != len(trial):
        raise ValueError("round counts differ; summarize separately")
    for a, b in zip(base, trial):
        if (a["round"], a["bots"]) != (b["round"], b["bots"]):
            raise ValueError("round number or protocol client count differs")
        row = dict(run="candidate_minus_baseline", round=a["round"], bots=a["bots"])
        for field in FIELDS:
            row[field] = b[field] - a[field] if a[field] is not None and b[field] is not None else None
        yield row


def trends(rows):
    for field in FIELDS:
        points = [(row["round"], row[field]) for row in rows if row[field] is not None]
        slope = None
        if len(points) >= 2:
            center = sum(i for i, _ in points) / len(points)
            slope = sum((i-center) * y for i, y in points) / sum((i-center)**2 for i, _ in points)
        yield dict(run=rows[0]["run"], metric=field, rounds=len(rows), valid_rounds=len(points),
                   first=points[0][1] if points else None, last=points[-1][1] if points else None,
                   slope_per_round=slope)


def write(path, rows):
    with path.open("w", newline="", encoding="utf-8") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(rows[0]))
        writer.writeheader()
        for row in rows:
            writer.writerow({key: round(value, 5) if isinstance(value, float) else value for key, value in row.items()})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("candidate", type=Path, nargs="?")
    parser.add_argument("-o", "--out", required=True, type=Path)
    args = parser.parse_args()
    base = read_rounds(args.baseline, "baseline")
    data, summary = list(base), list(trends(base))
    args.out.mkdir(parents=True, exist_ok=True)
    if args.candidate:
        trial = read_rounds(args.candidate, "candidate")
        differences = list(paired(base, trial))
        data.extend(trial)
        summary.extend(trends(trial))
        summary.extend(trends(differences))
        write(args.out / "retention_paired.csv", differences)
    write(args.out / "retention_rounds.csv", data)
    write(args.out / "retention_summary.csv", summary)
    for row in summary:
        if row["metric"] in ("managed_gen2_low_mib", "working_set_last_mib"):
            slope = row["slope_per_round"]
            value = f"{slope:.3f}" if slope is not None else "n/a"
            print(f"{row['run']} {row['metric']} valid={row['valid_rounds']}/{row['rounds']} slope={value} MiB/round")


if __name__ == "__main__":
    main()
