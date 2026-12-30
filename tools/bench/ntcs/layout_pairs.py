"""Recompute the layout crossover, refusing incomplete or mismatched medical runs."""
import argparse
import csv
import json
import math
from pathlib import Path
from statistics import mean


def load(folder, name, mode, arm):
    report = json.loads((folder / (name+".json")).read_text())
    with (folder / (name+".csv")).open() as stream:
        rows = list(csv.DictReader(stream))
    if len(rows) != 600 or any(int(r["tick"]) != i or int(r["frequency"]) != 10**9
                               for i,r in enumerate(rows,1)):
        raise ValueError(name+" incomplete timeline")
    ms = sorted(int(r["elapsed"])/1e6 for r in rows)
    expected = dict(rate=round(1000/mean(ms),3), p95=ms[569], p99=ms[593], maximum=ms[-1],
                    gc_pause_ms=sum(int(r["pause_100ns"]) for r in rows)/10000,
                    bytes_per_interval=round(mean(int(r["thread_bytes"]) for r in rows)))
    if any(not math.isclose(report[k], v, abs_tol=1e-6) for k,v in expected.items()):
        raise ValueError(name+" CSV mismatch")
    warnings = report["warnings"]
    if (not report["core_only"] or not report["fixed_inventory"] or report["arm"]!="medical-"+arm
            or any(v for k,v in warnings.items() if k!="steam_unavailable")
            or report["layout"] != dict(mode=mode, verified_items=4096, crates=256,
                                        loose_padding=report["added"]-4352)):
        raise ValueError(name+" wrong workload")
    if arm=="R" and report["constraints"] != dict(processors=2, parallel_hooks_installed=True,
            preparation_installed=True, solver_installed=True, omitted="none"):
        raise ValueError(name+" expected default two-CPU hooks")
    return report


def compare(folder, series):
    baseline = None
    for number in series:
        for mode in ("stored","loose"):
            pair = [load(folder,mode+number+arm,mode,arm) for arm in ("A","R")]
            for j in pair:
                observation = [j[k] for k in ("medical","nt_banner","items_afflictions","warnings")]
                if baseline is None:
                    baseline = observation
                if baseline != observation:
                    raise ValueError("different medical endpoints or runtime warnings")
            a,r = pair
            yield dict(series=number, layout=mode,
                       **{k:round(100*(r[k]/a[k]-1),2) for k in ("rate","p95","p99","bytes_per_interval")},
                       cgroup_cpu=round(100*(r["cgroup_sample"]["usage_usec"]/
                                            a["cgroup_sample"]["usage_usec"]-1),2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Signed percentage changes, RA / no RA minus one")
    parser.add_argument("folder",type=Path)
    parser.add_argument("series",nargs="+",type=int)
    args = parser.parse_args()
    if len(set(args.series)) != len(args.series):
        parser.error("duplicate series")
    print(json.dumps(list(compare(args.folder,map(str,args.series))),indent=2))
