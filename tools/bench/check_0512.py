"""Recheck the published 0.5.12 evidence, without game DLLs. Python 3.8+."""
import csv
from pathlib import Path
import subprocess
import sys
from statistics import median, mean

HERE = Path(__file__).resolve().parent
DATA = HERE.parents[1] / "docs/bench-data/ra-0512"


def require(ok, label):
    if not ok:
        raise ValueError(label)


def read(name):
    with (DATA / name).open(encoding="utf-8-sig") as f:
        return list(csv.DictReader(f))


def total(rows, k):
    return sum(int(r[k]) for r in rows)


def replay(script, args, expected):
    out = subprocess.check_output([sys.executable, "-I", str(HERE / script), *args], text=True)
    require(out.splitlines() == (DATA / expected).read_text(encoding="utf-8-sig").splitlines(), expected)
    print("PASS", expected)


def micro():
    lines = (DATA / "dev3/server-eventtest.txt").read_text(encoding="utf-8-sig").splitlines()
    start = lines.index("mode,n,round,operations,elapsed_ms,allocated_bytes")
    values = list(csv.DictReader(lines[start:start+73]))
    for size in ("32", "1024", "11684"):
        costs = []
        for mode in ("linear", "pending", "scan", "prefix"):
            sample = [float(r["elapsed_ms"])*1000/int(r["operations"]) for r in values
                      if r["mode"] == mode and r["n"] == size]
            require(len(sample) == 6, mode+" "+size)
            costs.append(f"{median(sample):.4f}")
        print("dev3 median us per call", size, "linear pending scan prefix", *costs)


def verify_event_runs():
    for row in read("runs.csv"):
        name = row["run"]
        samples = read(name+".csv")
        require(len(samples) == 7, name)
        for k in ("avg_update_ms", "p99_update_ms", "net_ms_per_s", "sim_per_wall", "alloc_mb_per_s", "gc_pause_ms"):
            require(abs(mean(float(r[k]) for r in samples[2:])-float(row[k])) <= .0000051, name+" "+k)
    for name in ("Join1","V1"):
        rows = read(name+".csv")
        require(total(rows, "event_rank_rejected") == 0, name+" rejected rank")
        require(total(rows, "pending_prefix_hits") == total(rows, "pending_prefix_verified") > 0, name+" unverified")
        checks = [s for s in (DATA/(name+"-network.txt")).read_text().splitlines()
                  if "entity event index: installed;" in s]
        require(len(checks) == 2*len(rows) and all("verify_mismatches=0" in s for s in checks), name+" mismatch")
        print("PASS", name, "pending", total(rows, "pending_event_lookups"), "unique", total(rows,"event_index_lookups"))


def verify_positions():
    counts = read("Probe1-probe.csv")
    for r in counts:
        require(sum(int(r[k]) for k in ("early","zero","missing","future","elapsed","invalid")) == int(r["total"]),
                "probe partition")
    print("probe", total(counts,"total"), "missing incl zero", total(counts,"zero_missing")+total(counts,"missing"))
    rows = read("Verify4.csv")
    require(total(rows,"position_bound_mismatches") == 0, "position mismatch")
    for k,v in (("position_interval_shortcuts","position_bound_checked"),("position_unrecorded","position_unrecorded_verified")):
        require(total(rows,k) > 0 and all(r[k]==r[v] for r in rows), "no checks for "+k)
        print("PASS", v, total(rows,v))


if __name__ == "__main__":
    micro()
    verify_event_runs()
    verify_positions()
    replay("history_check.py", [DATA], "history-summary.txt")
    replay("position_summary.py", [DATA], "position-summary.txt")
    replay("position_pairs.py", [DATA/"Pair1-pairs.csv", DATA/"Pair2-pairs.csv"], "paired-summary.txt")
    replay("position_pairs.py", [DATA/"Missing1-pairs.csv", DATA/"Missing2-pairs.csv"], "missing-summary.txt")
