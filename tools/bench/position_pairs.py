"""Audit balanced blocks of consecutive GameServer.Update calls that visited items."""
import csv
import math
import sys
from pathlib import Path
from statistics import mean, median


def audit(path):
    with path.open(encoding="utf-8-sig") as f:
        rows = list(csv.DictReader(f))
    if not rows or len(rows) % 4:
        raise ValueError("Incomplete sequence")
    print(path.name, len(rows))
    costs = {"A": [], "B": []}
    amount = {"A": [], "B": []}
    hits = {"A": 0, "B": 0}
    missing = "unrecorded" in rows[0]
    exits_by_mode = {"A": 0, "B": 0}
    blocks = []
    for start in range(0, len(rows), 4):
        group = rows[start:start+4]
        if "".join(r["mode"] for r in group) not in ("ABBA", "BAAB"):
            raise ValueError("Unbalanced group")
        batch = {"A": 0., "B": 0.}
        for r in group:
            k = r["mode"]
            n, m, exits = (int(r[key]) for key in ("hits", "computed", "unrecorded" if missing else "early"))
            if k == "A":
                bad = exits != 0
            elif missing:
                bad = not 0 <= exits <= m
            else:
                bad = exits != n
            exits_by_mode[k] += exits
            if min(n, m) < 0 or n+m == 0 or bad:
                raise ValueError("Counter reset or branch not active")
            ms = int(r["ticks"]) * 1000 / int(r["frequency"])
            costs[k].append(ms)
            amount[k].append(n+m)
            hits[k] += n
            batch[k] += ms / 2
        blocks.append(batch["B"]-batch["A"])
    if missing:
        print("unrecorded exits", exits_by_mode)
    if not exits_by_mode["B"]:
        raise ValueError("Unexercised path")
    for k in "AB":
        times = sorted(costs[k])
        print(k, "calls", len(times), "visited", sum(amount[k]), "bound", hits[k],
              f"mean_ms={mean(times):.5f} median_ms={median(times):.5f} p99_ms={times[math.ceil(.99*len(times))-1]:.5f}")
        if missing:
            print(k, f"p95_ms={times[math.ceil(.95*len(times))-1]:.5f}",
                  "over5", sum(x > 5 for x in times), "over16.667", sum(x > 16.667 for x in times))
    print(f"mean delta={100*(mean(costs['B'])/mean(costs['A'])-1):+.2f}%")
    print(f"blocks={len(blocks)} B faster={sum(x<0 for x in blocks)} mean_delta_ms={mean(blocks):+.5f} median_delta_ms={median(blocks):+.5f}")
    # Descriptive sensitivity to time variation. Keep adjacent groups together.
    for i in range(4):
        part = blocks[len(blocks)*i//4:len(blocks)*(i+1)//4]
        if part:
            print(f"quarter {i+1} mean_delta_ms={mean(part):+.5f}")


for name in sys.argv[1:]:
    audit(Path(name))
