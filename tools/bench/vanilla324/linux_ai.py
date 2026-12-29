"""Recompute the isolated dev12 and dev20 Linux AI ablations, never pool independent runs."""
from pathlib import Path
import json
import runpy
from statistics import mean, median

fixed = runpy.run_path(str(Path(__file__).with_name("fixed.py")))
require = fixed["require"]


def analyze(name, with_cpu, dev20=False):
    data = fixed["DATA"].parent / "ra-100-pep41" / "scans" if dev20 else fixed["DATA"] / "linux"
    build = "v11541-dev-1000-20" if dev20 else "v11541-dev-1000-12"
    meta = json.loads((data / (name + ".frames.json")).read_text())
    frames = fixed["read"](data / (name + ".frames.csv"))
    n = len(frames)
    require(meta["channel"] == "ReleaseLinux" and meta["revision"] == "c2f136acb6"
            and meta["build"] == build and meta["lua"] and not meta["projectep"]
            and meta["ticks"] == n == 640 and meta["warmup"] == 120
            and min(meta["scans"], meta["rules"]) > 0, "unexpected run")
    require(all(r["enabled"] == r["live"] == 324 for r in frames), "inactive actors")
    census = fixed["read_extra"](data / (name + ".world.csv"), "world", n)
    print(name, "world counts", sorted(set((r["items"], r["physics"], r["world"]) for r in census)))
    if dev20:
        require(all((r["items"], r["physics"], r["world"]) == (5680, 15615, 16015)
                    for r in census), "world count changed")
        hits = fixed["scan_counts"](data / (name + ".scans.csv"), frames, meta)
        for arm in "ABCD":
            print(arm, "hits", {k:sum(h[k] for h, r in zip(hits, frames) if r["arm"] == arm)
                                for k in ("scans", "rules")})
    fields = ["main_bytes", "interval_ms"]
    if with_cpu:
        cpu = fixed["read_extra"](data / (name + ".cpu.csv"), "cpu", n)
        for r, c in zip(frames, cpu):
            r["cpu_ms"] = c["thread_cpu_ns"] / 1e6
            require(r["cpu_ms"] > 0, "missing CPU time")
        fields.append("cpu_ms")
        for r in sorted(frames, key=lambda r: -r["interval_ms"])[:3]:
            print("tail", r["tick"], r["interval_ms"], r["cpu_ms"], r["gc_pause_ms"])
    for arm in "ABCD":
        part = [r for r in frames if r["arm"] == arm]
        print(arm, "means", {k:round(mean(r[k] for r in part), 3) for k in fields},
              "p99", fixed["stats"](part)["p99"])
    blocks = [frames[i:i+16] for i in range(0, n, 16)]
    reductions(fields, blocks)
    if dev20:
        # Keep the full-window estimate above. A pause may reflect earlier arms.
        clean = [b for b in blocks if not any(r["gc_pause_ms"] or r["gen0"] or
                                             r["gen1"] or r["gen2"] for r in b)]
        print("sensitivity only: no GC in block", len(clean), "/", len(blocks))
        if clean:
            reductions(fields, clean)


def reductions(fields, blocks):
    for key in fields:
        for arm in "BCD":
            changes = []
            for block in blocks:
                costs = {a:sum(r[key] for r in block if r["arm"] == a) for a in "ABCD"}
                changes.append(100*(1-costs[arm]/costs["A"]))
            print(key, arm, "median reduction %", round(median(changes), 2),
                  "wins", sum(x > 0 for x in changes), "/", len(changes))


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser()
    parser.add_argument("--dev20", action="store_true")
    if parser.parse_args().dev20:
        for name in ("scan20a", "scan20b"):
            analyze(name, True, True)
    else:
        analyze("a", False)
        analyze("b", True)
