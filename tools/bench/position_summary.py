"""Read curated CSV + scene files and check the actual switch plan, not elapsed time."""
import csv
import re
import sys
from pathlib import Path
from statistics import mean

path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("docs/bench-data/ra-0512")
names = sys.argv[2:] or ["Pos1", "Pos2"]
keys = ("net_ms_per_s", "avg_net_ms", "p99_net_ms", "avg_update_ms", "p99_update_ms", "sim_per_wall")
total = {"A": [], "B": [], "V": []}


def summarize(groups):
    for key in keys:
        a, b = (mean(float(r[key]) for r in groups[k]) for k in "AB")
        print(f"{key} A={a:.5f} B={b:.5f} delta={100*(b/a-1):+.2f}%")
    for k in "VAB":
        checked, errors, exits, hits = (sum(int(r[f]) for r in groups[k]) for f in
            ("position_bound_checked", "position_bound_mismatches", "position_early_exits", "position_interval_shortcuts"))
        print(f"{k} windows={len(groups[k])} checked={checked} errors={errors} early={exits} shortcuts={hits}")
        if errors or (k == "V" and not checked) or (k == "B" and not exits):
            raise ValueError("Position verification or activation failed")


for name in names:
    with (path / (name+".csv")).open(encoding="utf-8-sig") as f:
        windows = list(csv.DictReader(f))
    log = (path / (name+"-scene.txt")).read_text(encoding="utf-8-sig")
    switches = re.findall(r"position window=(\d+) mode=([VAB])", log)
    plan, before = re.search(r"position plan ([VAB]+) after window (\d+)", log).groups()
    if switches != [(str(int(before)+1+i), k) for i, k in enumerate(plan)]:
        raise ValueError("missing or inconsistent plan")
    print(name, plan)
    groups = {k: [] for k in "ABV"}
    for index, mode in switches:
        row = windows[int(index)-1]
        if int(row["position_early_enabled"]) != int(mode != "A"):
            raise ValueError("wrong setting at end of window " + index)
        if mode == "A" and int(row["position_early_exits"]):
            print("carry-over in window", index, "early exits", row["position_early_exits"])
        groups[mode].append(row)
        total[mode].append(row)
    summarize(groups)
print("Pooled windows (descriptive)")
summarize(total)
