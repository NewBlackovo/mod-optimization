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
SIDECARS = {"cpu": ["tick", "thread_cpu_ns"],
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
        if kind == "host" and i > 0:
            require(row["rss_before"] == rows[i-1]["rss_after"], "nonadjacent host samples")
    return rows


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
        rows = [{key:r[key] for key in COUNTERS} for r in csv.DictReader(f)]
    require(rows and all(re.fullmatch(r"\d+(?:\.\d+)?", s) for row in rows for s in row.values()),
            "empty or unexpected diagnostics")
    with out.open("x", newline="", encoding="ascii") as f:
        writer = csv.DictWriter(f, fieldnames=COUNTERS, lineterminator="\n")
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


def export(run, out, *, linux_private=False):
    log = (run / "log.txt").read_text(encoding="utf8", errors="replace")
    def marker(pattern):
        matches = re.findall("^" + pattern + "$", log, re.M)
        require(len(matches) == 1, "missing or repeated " + pattern)
        return matches[0]
    if linux_private:
        marker(r"EP_AUDIT_HOOK 1\.15\.41\.0")
        marker(r"  Server started")
        require("RA_ABLATION scans=" in log, "expected isolated AI lab")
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
                               r"\((ReleaseWindows|UnstableWindows|ReleaseLinux), .*revision ([0-9a-f]+)\)")
    require((channel == "ReleaseLinux") == linux_private, "wrong capture platform")
    builds = re.findall(r"^\[ReboundGuard\] loaded; .*?build=(v\d+-dev-\d+-\d+);", log, re.M)
    require(len(builds) <= 1 and "duplicate plugin instance ignored" not in log and
            "compilation failed" not in log.lower(), "plugin load error")
    summary = dict(channel=channel, revision=revision, ticks=count, warmup=warmup, thread=thread,
                   lua="LuaCs running state entered" in log, build=builds[0] if builds else None,
                   projectep="Dedicated Server (ProjectEP)" in log)
    if linux_private:
        require(summary["lua"] and summary["build"] == "v11541-dev-1000-12" and
                revision == "c2f136acb6" and not summary["projectep"] and "arm" in rows[0],
                "unexpected Linux setup")
    if "arm" in rows[0]:
        a, b = map(int, marker(r"RA_ABLATION scans=(\d+) rules=(\d+)"))
        require(a > 0 and b > 0, "inactive arm")
        summary.update(scans=a, rules=b)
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
    if (run / "counters.csv").is_file() and summary["build"] == "v11541-dev-1000-12":
        export_counters(run / "counters.csv", out.with_name(stem+".counters.csv"))
    for kind, header in SIDECARS.items():
        file = run / ("ticks.csv." + kind)
        if file.is_file():
            extra = read_extra(file, kind, count)
            with out.with_name(stem+"."+kind+".csv").open("x", newline="", encoding="ascii") as f:
                writer = csv.DictWriter(f, fieldnames=header, lineterminator="\n")
                writer.writeheader()
                writer.writerows(extra)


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
    parser.add_argument("--export", nargs=2, type=Path, metavar=("RUN", "OUT.frames.csv"))
    parser.add_argument("--counters", nargs=2, type=Path, metavar=("SOURCE", "OUT.counters.csv"))
    parser.add_argument("--systems", nargs=2, type=Path, metavar=("LOG", "OUT.systems.csv"))
    parser.add_argument("--data", type=Path, default=DATA)
    args = parser.parse_args()
    if args.export:
        export(*args.export, linux_private=args.linux_private)
    elif args.counters:
        export_counters(*args.counters)
    elif args.systems:
        export_systems(*args.systems)
    else:
        report(args.data)
