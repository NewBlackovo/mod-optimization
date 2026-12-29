"""Recheck dev20 private server allocation attribution. No pooled timing comparisons."""
import json
import runpy
from pathlib import Path
from statistics import mean

fixed = runpy.run_path(str(Path(__file__).with_name("fixed.py")))
data = fixed["DATA"].parent / "ra-100-pep41" / "allocations"
require = fixed["require"]



def report(name, kind):
    scopes = fixed["CREW" if kind == "crew" else "SCOPES"]
    meta = json.loads((data / f"{name}.frames.json").read_text())
    fixed["verify_linux_arm"](meta, "v11541-dev-1000-20")
    require(meta["allocations"] == kind and meta["channel"].endswith("Linux")
            and meta["warmup"] == 32 and meta["ticks"] == 384, "unexpected run")
    frames = fixed["read"](data / f"{name}.frames.csv")
    require(len(frames) == 384 and all(r["live"] == r["enabled"] == 324 for r in frames), "actors")
    world = fixed["read_extra"](data / f"{name}.world.csv", "world", len(frames))
    require(all((w["items"], w["physics"], w["world"]) == (5680, 15615, 16015) for w in world), "world")
    path = data / f"{name}.{kind}.csv"
    rows = fixed["allocations"](path, frames, True, kind)
    print(name, "GC step, pause ms, gen0/1/2, bytes")
    for row, frame in zip(rows, frames):
        row["main_bytes"] = frame["main_bytes"]
        row["outside"] = frame["main_bytes"] - sum(row[k] for k in scopes)
        if frame["gc_pause_ms"] or frame["gen0"]:
            print(*(frame[k] for k in ("tick", "gc_pause_ms", "gen0", "gen1", "gen2", "main_bytes")))
    keys = ["main_bytes", *scopes, "outside"]
    print("calls", *(sum(r[k+"_calls"] for r in rows) for k in scopes))
    if kind == "crew":
        scans = sum(row["targets_calls"] for row in rows)
        print("B per target scan", round(sum(row["targets"] for row in rows) / scans))
    total = sum(row["main_bytes"] for row in rows)
    print("share %", *(round(100 * sum(row[k] for row in rows) / total, 2) for k in keys[1:]))
    print("steps, mean bytes", *keys)
    for a, b in [(1, 384), (9, 16), (17, 24), (25, 32), (245, 255), (256, 266), (267, 277)]:
        print(f"{a}-{b}", *(round(mean(row[k] for row in rows[a-1:b])) for k in keys))


if __name__ == "__main__":
    for run in ("alloc1", "alloc2"):
        report(run, "alloc")
    for run in ("crew1", "crew2"):
        report(run, "crew")
