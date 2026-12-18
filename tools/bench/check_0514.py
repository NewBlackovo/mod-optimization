"""Recompute RA 0.5.14 loopback results from redacted evidence. Python 3.11+."""
from collections import Counter
from datetime import datetime, timedelta
from pathlib import Path
from statistics import fmean, median
import argparse
import csv
import random
import re

root = Path(__file__).resolve().parents[2] / "docs/bench-data/ra-0514"


def read(name):
    return (root / name).read_text(encoding="utf-8").splitlines()


def csvrows(name):
    return list(csv.DictReader(read(name)))


def require(test, detail):
    if not test:
        raise ValueError(detail)


def run(tag):
    begin, end, clients, length = read(tag + "-period.txt")
    start = datetime.fromisoformat(begin)
    stop = datetime.fromisoformat(end)
    samples = read(tag + "-clients.txt")
    require(len(samples) == int(length) and f" live={clients} " in samples[-1], tag + " clients")
    require(all("disconnects=0 last_error=none" in s for s in samples), tag + " disconnected")
    live = [int(re.search(r"events=(\d+)", s)[1]) for s in samples if f" live={clients} " in s]
    require(len(live) > 1 and live[-1] >= live[0], tag + " events")
    meta, = read(tag + "-build.txt")
    expected = ("0513-3" if tag.startswith(("Base", "Ref", "Post")) else
                "0514-1" if tag in ("PilotMix32", "Check14a") else "0514-2")
    require("v11540-dev-" + expected + ";" in meta and "game=1.15.40.0;" in meta, tag + " build")
    scene = read(tag + "-scene.txt")
    if tag == "Burst32":
        require(any("fire: 220/s," in s for s in scene) and
                not any("loose: queued" in s for s in scene), tag + " isolated fire scene")
    if "Mix" in tag or tag.startswith("Toggle") or tag == "Check14b":
        require(any("loose: queued 4500 " in s for s in scene) and
                any("fire: 155/s," in s for s in scene), tag + " workload")
    rows = csvrows(tag + ".csv")
    verify = tag.startswith("Check")
    for key in ("ri_mismatch", "lw_mismatch", "batch_mismatches", "position_bound_mismatches"):
        require(all(int(r.get(key, 0)) == 0 for r in rows), tag + " " + key)
    counts = tuple(sum(int(r.get(k, 0)) for r in rows) for k in ("ri_checked", "lw_checked"))
    require(all((v > 0) == verify for v in counts), tag + " verification")
    if verify:
        print(tag, "verified", *counts, "mismatches=0")
        return
    if (root / (tag + "-pairs.csv")).exists():
        return paired(tag, int(clients))
    # All full intervals after a common 10 s warmup. No removal of slow windows.
    steady = [r for r in rows if start + timedelta(seconds=10 + float(r["wall_s"]))
              <= datetime.fromisoformat(r["utc"]) <= stop]
    require(len(steady) >= 3, tag + " intervals")
    def avg(key):
        return fmean(float(r[key]) for r in steady)
    def total(key):
        return sum(int(r.get(key, 0)) for r in steady)
    print(f'{tag:13} {len(steady)} windows  items={avg("items"):.0f}  net={avg("avg_net_ms"):.4f}  '
          f'p99={avg("p99_net_ms"):.3f}  net_ms/s={avg("net_ms_per_s"):.2f}  '
          f'alloc={avg("alloc_mb_per_s"):.3f}  sim={avg("sim_per_wall"):.4f}  '
          f'update={avg("avg_update_ms"):.3f}  rate={avg("updates_per_s"):.2f}  events={live[-1]}')
    if expected != "0513-3":
        print(" ", " ".join(k+"="+str(total(k)) for k in (
            "ri_builds","ri_scans","ri_clients","ri_stamps","ri_possible","ri_pending","ri_visits",
            "ri_fallback","lw_spawns","lw_removes","lw_fills","lw_shared","lw_planned","lw_overflow","lw_native")))
    return dict(windows=steady, net=avg("avg_net_ms"), p99=avg("p99_net_ms"),
                alloc=avg("alloc_mb_per_s"), sim=avg("sim_per_wall"), rate=avg("updates_per_s"),
                update=avg("avg_update_ms"), items=avg("items"), live=live[-1])


def paired(tag, clients):
    rows = csvrows(tag + "-pairs.csv")
    require(len(rows) == 600, tag + " incomplete")
    require(all(int(r["clients"]) == clients and int(r["ticks"]) > 0 for r in rows), tag + " recipients")
    require(all(int(r["overflow"]) == 0 for r in rows if r["mode"] not in "EF"), tag + " planner flags")
    require(all(int(r["shared"]) == 0 for r in rows if r["mode"] in "ABC"), tag + " template flags")
    def ms(r):
        return int(r["ticks"])*1000/int(r["frequency"])
    blocks = []
    for i in range(0, len(rows), 12):
        chunk = rows[i:i+12]
        seq = "".join(r["mode"] for r in chunk)
        require(Counter(seq[:6]) == Counter("ABCDEF") and seq == seq[::-1], tag + " design")
        blocks.append({k: fmean(ms(r) for r in chunk if r["mode"] == k) for k in "ABCDEF"})
    print(tag, len(blocks), "blocks, GameServer.Update with item sends only")
    for k in "ABCDEF":
        part = [r for r in rows if r["mode"] == k]
        print(f' {k} mean={fmean(map(ms, part)):.4f} median={median(map(ms, part)):.4f}',
              *(key+"="+str(sum(int(r[key]) for r in part)) for key in ("visits","shared","overflow","removes")))
    comparisons, robust = {}, {}
    medians={k:median(ms(r) for r in rows if r["mode"]==k) for k in "ABCDEF"}
    rng = random.Random(514)
    for a,b in ("AF","AB","BC","AC","AD","DE","AE","CF","EF"):
        # Resample full 12-send blocks, preserving all paired observations.
        def saving(group):
            return 100*(1-sum(q[b] for q in group)/sum(q[a] for q in group))
        draws = sorted(saving(rng.choices(blocks,k=len(blocks))) for _ in range(5000))
        # Show how much the ratios change if any single full block is removed.
        loo=[saving(blocks[:i]+blocks[i+1:]) for i in range(len(blocks))]
        robust[a+b]=(100*(1-medians[b]/medians[a]),min(loo),max(loo),
                     median(100*(1-q[b]/q[a]) for q in blocks))
        comparisons[a+b]=(saving(blocks), draws[125], draws[4874], sum(q[b]<q[a] for q in blocks))
        print(f' {a}->{b} saved={saving(blocks):.2f}% block CI=[{draws[125]:.2f},{draws[4874]:.2f}] '
              f'wins={sum(q[b]<q[a] for q in blocks)}/{len(blocks)} '
              f'median_change={robust[a+b][0]:.2f}% leave_one_block_out=[{min(loo):.2f},{max(loo):.2f}] '
              f'median_block_saving={robust[a+b][3]:.2f}%')
    return dict(comparisons=comparisons, means={k:fmean(q[k] for q in blocks) for k in "ABCDEF"},
                medians=medians, robust=robust, blocks=blocks)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("tags", nargs="*")
    tags = cli.parse_args().tags or sorted(p.name[:-11] for p in root.glob("*-period.txt"))
    data = {tag: run(tag) for tag in tags}
    for n in (16,32):
        for ref in ("Base","Ref","Post"):
            a,b = ref+"Mix"+str(n), "DevMix"+str(n)
            if a in data and b in data:
                print(a, "->", b, "change % (net, p99, alloc, sim)",
                      *(round((data[b][k]/data[a][k]-1)*100,2) for k in ("net","p99","alloc","sim")))
