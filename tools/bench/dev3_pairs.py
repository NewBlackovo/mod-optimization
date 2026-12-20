"""Analyze same-session ABBA blocks. This isolates three simulation paths, not a build comparison."""
from pathlib import Path
from statistics import median
import csv
import sys

root = Path(__file__).resolve().parents[2]/"docs/bench-data/ra-100-dev3"


def read(tag):
    samples = list(csv.DictReader((root/(tag+"-steps.csv")).open(encoding="ascii")))
    if len(samples) != 192:
        raise ValueError(f"{tag} incomplete blocks")
    for index in range(48):
        batch = samples[4*index:4*index+4]
        if ("".join(x["mode"] for x in batch) != "ABBA" or
                any(int(x["period"])!=index or int(x["block"])!=j or int(x["steps"])!=12
                    for j,x in enumerate(batch))):
            raise ValueError(f"{tag} wrong order at {index}")
        row = dict(run=tag,period=index)
        for key in ("total_ms","bytes"):
            off,on = (sum(float(x[key]) for x in batch if x["mode"]==mode)/24 for mode in ("A","B"))
            if min(off,on) <= 0:
                raise ValueError("invalid measurement")
            row[key+"_off"]=off
            row[key+"_on"]=on
            row[key+"_pct"]=100*(on/off-1)
        yield row


def main():
    rows = []
    for tag in sys.argv[1:] or ["Pair3Crew16","Pair3Crew32"]:
        results=list(read(tag))
        rows.extend(results)
        for key in ("total_ms","bytes"):
            changes=[x[key+"_pct"] for x in results]
            print(f"{tag} {key} paired median {median(changes):+.3f}% improved={sum(x<0 for x in changes)}/48")
    out=root/"pairs.csv"
    with out.open("w",encoding="ascii",newline="") as f:
        writer=csv.DictWriter(f,fieldnames=list(rows[0]),lineterminator="\n")
        writer.writeheader()
        writer.writerows({k:round(v,6) if isinstance(v,float) else v for k,v in row.items()} for row in rows)


if __name__=="__main__":
    main()
