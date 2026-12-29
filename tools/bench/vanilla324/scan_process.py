"""Independent-process default vs AI pair. Keep both time directions visible."""
import argparse
import json
import runpy
from pathlib import Path
from statistics import mean

fixed = runpy.run_path(str(Path(__file__).with_name("fixed.py")))
require = fixed["require"]
root = fixed["DATA"].parent / "ra-100-pep41"


def measure(name):
    data = root / ("scan-parked" if name.startswith("idle") else "scan-process")
    meta = json.loads((data / (name + ".frames.json")).read_text())
    fixed["verify_linux_arm"](meta, "v11541-dev-1000-20")
    require(meta["process_arm"] == name[-1] and meta["channel"] == "ReleaseLinux" and
            meta["ticks"] == 512 and meta["warmup"] == 120, "wrong arm or window")
    start, end = meta["scan_start"], meta["scan_end"]
    fixed["process_counts"](name[-1], start, end, meta.get("parked"))
    frames = fixed["read"](data / (name + ".frames.csv"))
    require(len(frames) == 512 and all(f["enabled"] == f["live"] == 324 and "arm" not in f
                                      for f in frames), "wrong actor count or mixed run")
    world = fixed["read_extra"](data / (name + ".world.csv"), "world", 512)
    require(all((r["items"], r["physics"], r["world"]) == (5680, 15615, 16015)
                for r in world), "world drift")
    cpu = fixed["read_extra"](data / (name + ".cpu.csv"), "cpu", 512)
    require(all(r["thread_cpu_ns"] > 0 for r in cpu), "missing thread CPU")
    metrics = fixed["stats"](frames)
    metrics["cpu_ms"] = round(mean(r["thread_cpu_ns"] for r in cpu) / 1e6, 4)
    print(name, "hits", [b-a for a, b in zip(start, end)], metrics)
    return metrics


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--parked", action="store_true")
    prefix, arm = ("idle", "I") if parser.parse_args().parked else ("proc", "D")
    a, d, e, b = [measure(f"{prefix}{i}{mode}") for i, mode in enumerate(("A", arm, arm, "A"), 1)]
    for label, base, candidate in ((f"A-{arm}", a, d), (f"{arm}-A", b, e)):
        print(label, "positive = better, percent")
        for key in ("tps", "p95", "p99", "maximum", "cpu_ms", "main_B_per_tick", "gc_ms"):
            print(key, round((candidate[key]/base[key]-1)*(100 if key == "tps" else -100), 2)
                  if base[key] else "n/a")
