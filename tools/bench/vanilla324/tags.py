"""Validate and summarize dev13 within-process tag runs. Each block spans 16 ticks."""
from pathlib import Path
import json
import runpy
from statistics import median

fixed = runpy.run_path(str(Path(__file__).with_name("fixed.py")))
require = fixed["require"]
DATA = fixed["DATA"].with_name("ra-100-dev13")


def analyze(name, order, data=DATA):
    def file(extension):
        return data / (name + "." + extension)
    meta = json.loads(file("frames.json").read_text(encoding="ascii"))
    rows = fixed["read"](file("frames.csv"))
    n = len(rows)
    require(meta["build"] == "v11541-dev-1000-13" and meta["lua"] and not meta["projectep"]
            and meta["revision"] == "c2f136acb6" and meta["channel"] == "ReleaseWindows"
            and meta["ticks"] == n == 1024 and meta["warmup"] == 120 and meta["tag_order"] == order,
            "unexpected run")
    tags = fixed["read_tags"](file("tags.csv"), n, order)
    host = fixed["read_extra"](file("host.csv"), "host", n)
    world = fixed["read_extra"](file("world.csv"), "world", n)
    for row, counts, costs, census in zip(rows, tags, host, world):
        row.update(counts)
        row.update(costs)
        require(row["enabled"] == row["live"] == 324 and costs["thread_cycles"] > 0,
                "inactive actors or missing CPU data")
        require((census["items"], census["physics"], census["world"]) == (5680,15615,16015),
                "world diverged")
    print(name, order)
    for arm in "AB":
        part = [r for r in rows if r["arm"] == arm]
        stat = fixed["stats"](part)
        print(arm, {k: stat[k] for k in ("tps","p99","maximum","main_B_per_tick","gc_ms")},
              {k: sum(r[k] for r in part) for k in ("scans","lists","thread_cycles")})
    results = {}
    for key in ("queries","rejected","checked"):
        results[key] = sum(r[key] for r in rows)
    print("screen totals", results)
    for key in ("interval_ms", "thread_cycles", "main_bytes", "lists", "scans"):
        def diff(part):
            a, b = (sum(r[key] for r in part if r["arm"] == arm) for arm in "AB")
            require(a > 0 and b > 0, "empty block")
            return 100*(1-b/a)
        pairs = [diff(rows[i:i+16]) for i in range(0, n, 16)]
        print(key, "median block reduction %", round(median(pairs), 3), "wins",
              sum(x > 0 for x in pairs), "/", len(pairs), "aggregate %", round(diff(rows), 3))
    return results


if __name__ == "__main__":
    f, r = "ABBABAAB", "BAABABBA"
    runs = [analyze("s"+str(i), order) for i, order in enumerate((f,r,r,f), 1)]
    q, absent, checked = [sum(run[k] for run in runs) for k in ("queries","rejected","checked")]
    print("queries", q, "proved absent", absent, "exact", checked,
          "rejected %", round(100*absent/(absent+checked), 4))
