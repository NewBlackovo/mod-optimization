"""Compare adjacent eight-tick blocks in each isolated Linux server process."""
import json
import runpy
from pathlib import Path
from statistics import mean, median

fixed = runpy.run_path(str(Path(__file__).with_name("fixed.py")))
require = fixed["require"]
data = fixed["DATA"].parent / "ra-100-pep41" / "reader-pairs"


def report(order):
    meta = json.loads((data / f"{order}.frames.json").read_text())
    fixed["verify_linux_arm"](meta, "v11541-dev-1000-20")
    require(meta["channel"] == "ReleaseLinux" and meta["reader_order"] == order and
            meta["reader"] == "reader" and meta["warmup"] == 32, "unexpected setup")
    frames = fixed["read"](data / f"{order}.frames.csv")
    count = len(frames)
    require(count == meta["ticks"] == 384, "different window")
    cpu = fixed["read_extra"](data / f"{order}.cpu.csv", "cpu", count)
    world = fixed["read_extra"](data / f"{order}.world.csv", "world", count)
    locks = fixed["read_reader"](data / f"{order}.reader.csv", count, order)
    for frame, clock, state in zip(frames, cpu, world):
        require(frame["enabled"] == frame["live"] == 324 and
                (state["items"], state["physics"], state["world"]) == (5680, 15615, 16015),
                "world drift")
        frame["cpu_ms"] = clock["thread_cpu_ns"] / 1e6
        require(frame["cpu_ms"] > 0, "missing CPU time")
    print(order, "hits", sum(r["hits"] for r in locks), "fallback", sum(r["fallback"] for r in locks))
    for arm in "AB":
        subset = [frame for frame, lock in zip(frames, locks) if lock["arm"] == arm]
        stats = fixed["stats"](subset)
        print(arm, "tps", stats["tps"], "p95", stats["p95"], "p99", stats["p99"],
              "gc_ms", stats["gc_ms"], "cpu_ms", round(mean(r["cpu_ms"] for r in subset), 4),
              "bytes", stats["main_B_per_tick"])
    pauses = [(r["tick"], lock["arm"], r["gc_pause_ms"])
              for r, lock in zip(frames, locks) if r["gc_pause_ms"] > 0]
    print("GC tick, arm, ms", pauses)
    for field in ("cpu_ms", "main_bytes", "interval_ms"):
        reductions = []
        for start in range(0, count, 16):
            totals = {"A": 0, "B": 0}
            for i in range(start, start + 16):
                totals[locks[i]["arm"]] += frames[i][field]
            require(totals["A"] > 0, "zero baseline")
            reductions.append(100 * (1 - totals["B"] / totals["A"]))
        print(field, "median paired reduction %", round(median(reductions), 2),
              "wins", sum(v > 0 for v in reductions), "/", len(reductions))


    return frames, locks


def balanced(first, reverse):
    # Within each 16-tick pair, the second process swaps the treatment.
    # Pool equivalent tick positions before calculating the reduction.
    frames, locks = first
    other, switched = reverse
    require(all(a["arm"] != b["arm"] for a, b in zip(locks, switched, strict=True)),
            "expected opposite treatments")
    for field in ("cpu_ms", "main_bytes", "interval_ms"):
        reductions = []
        clean = []
        for start in range(0, len(frames), 16):
            totals = {"A": 0, "B": 0}
            paused = False
            for i in range(start, start + 16):
                totals[locks[i]["arm"]] += frames[i][field]
                totals[switched[i]["arm"]] += other[i][field]
                if frames[i]["gc_pause_ms"] or other[i]["gc_pause_ms"]:
                    paused = True
            reduction = 100 * (1 - totals["B"] / totals["A"])
            reductions.append(reduction)
            if not paused:
                clean.append(reduction)
        print("balanced", field, "median reduction %", round(median(reductions), 2),
              "wins", sum(v > 0 for v in reductions), "/", len(reductions),
              "GC-free sensitivity median %", round(median(clean), 2) if clean else None,
              "pairs", len(clean))


if __name__ == "__main__":
    balanced(report("ABBABAAB"), report("BAABABBA"))
