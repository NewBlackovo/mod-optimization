"""Recompute the fixed-size Linux pilot. Each process has equal weight."""
import json
import runpy
from pathlib import Path
from statistics import mean, median

fixed = runpy.run_path(str(Path(__file__).with_name("fixed.py")))
require = fixed["require"]
data = fixed["DATA"].parent / "ra-100-pep41"
arms = {"d": "pep-efac4e6e", "m": "pep-2d3e9ea", "r": "v11541-rc-1000-1"}
fields = ("tps", "p95", "p99", "main_B_per_tick", "cpu_ms", "gc_ms")


def measure(name, expected, reader=None):
    meta = json.loads((data / f"{name}.frames.json").read_text())
    fixed["verify_linux_arm"](meta, expected)
    require(meta.get("reader") == reader, "wrong reader mode")
    if reader:
        print(name, "allocated bytes per 100000 reads", meta["reader_bytes"])
    require(meta["channel"].endswith("Linux") and meta["warmup"] == 32 and meta["ticks"] == 160,
            "different platform or window")
    rows = fixed["read"](data / f"{name}.frames.csv")
    require(len(rows) == 160 and all(r["enabled"] == r["live"] == 324 for r in rows), "unequal actors")
    world = fixed["read_extra"](data / f"{name}.world.csv", "world", len(rows))
    require(all((r["items"], r["physics"], r["world"]) == (5680, 15615, 16015)
                for r in world), "unequal world")
    cpu = fixed["read_extra"](data / f"{name}.cpu.csv", "cpu", len(rows))
    require(all(r["thread_cpu_ns"] > 0 for r in cpu), "missing main thread samples")
    result = fixed["stats"](rows)
    result["cpu_ms"] = mean(r["thread_cpu_ns"] for r in cpu) / 1e6
    print(name, *(round(result[f], 4) for f in fields))
    return result


def compare(candidate_runs, baseline_runs, label):
    print(label, "positive = better, percent")
    for field in fields:
        baseline = median(x[field] for x in baseline_runs)
        candidate = median(x[field] for x in candidate_runs)
        direction = 1 if field == "tps" else -1
        delta = 100 * direction * (candidate / baseline - 1) if baseline else None
        print(field, round(delta, 2) if delta is not None else "n/a")


if __name__ == "__main__":
    print("run", *fields)
    # The first Dev pilot overlapped compilation. Exclude all pilot runs from comparisons.
    for name in ("m2", "d2", "r3"):
        measure(name, arms[name[0]])
    runs = {}
    for name in ("d4", "r4", "m4", "m5", "r5", "d5"):
        runs.setdefault(name[0], []).append(measure(name, arms[name[0]]))
    for opponent in ("m", "d"):
        compare(runs["r"], runs[opponent], "RA vs " + arms[opponent])

    print("dev20 reader-only experiment")
    experiment = {"reader": [], "native": []}
    for name in ("reader20", "native20", "native21", "reader21"):
        mode = name[:-2]
        experiment[mode].append(measure(name, "v11541-dev-1000-20", mode))
    compare(experiment["reader"], experiment["native"], "dev20 reader vs native")
