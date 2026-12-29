"""Summarize offline A/I/D and JIT trials. No conversion to game TPS."""
import csv
from pathlib import Path
from statistics import median

data = Path(__file__).resolve().parents[3]/"docs/bench-data/ra-100-pep41/scan-parked"
# T = D with AggressiveOptimization on ItemTargetRules.Scan only.
series = {"micro": "AIDDIA", "solo": "AIDDIA", "compare": "DTTD",
          "reverse": "TDDT", "confirm": "DTTDTDDT"}


def read_run(rows, arm):
    if len(rows) != 32:
        raise ValueError("partial micro run")
    values = {"ignored": [], "rules": []}
    for i, row in enumerate(rows):
        _, mode, method, *fields = row
        batch, count, ticks, hz, allocated, gen0 = map(int, fields)
        if (mode != ("D" if arm == "T" else arm) or batch != i//2 or
                method != ("ignored", "rules", "rules", "ignored")[i%4] or
                count != (256 if method == "ignored" else 8192) or
                min(ticks, hz) <= 0 or min(allocated, gen0) < 0):
            raise ValueError("unexpected micro row")
        if batch >= 4:
            values[method].append((ticks * 1e9 / hz / count, allocated / count))
    return [median(field) for samples in values.values() for field in zip(*samples)]


if __name__ == "__main__":
    with (data/"micro.csv").open(encoding="ascii") as f:
        rows = list(csv.reader(f))
    print("run variant ignored_ns ignored_B rules_ns rules_B")
    for prefix, arms in series.items():
        results = []
        for i, arm in enumerate(arms, 1):
            name = prefix + str(i)
            part = rows[:32]
            del rows[:32]
            if any(row[0] != name for row in part):
                raise ValueError("wrong process order")
            metrics = read_run(part, arm)
            print(name, arm, *(round(x, 3) for x in metrics))
            results.append(metrics[2])
        if "T" in arms:
            reductions = []
            for i in range(0, len(arms), 2):
                pair = dict(zip(arms[i:i+2], results[i:i+2]))
                reductions.append(100*(1-pair["T"]/pair["D"]))
            print("rule time reduction %", *(round(x, 2) for x in reductions))
    if rows:
        raise ValueError("extra micro rows")
