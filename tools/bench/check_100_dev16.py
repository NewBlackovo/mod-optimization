"""Recompute paired mixed FIFO experiments. Zero graphics, players or network."""
from pathlib import Path
from statistics import median
import gzip
import runpy
import re

data = Path(__file__).resolve().parents[2]/"docs/bench-data/ra-100-dev16"
header = "future,n,prefix,recent,block,fast,ticks,hz,bytes,adds,late"


def require(test, msg):
    if not test:
        raise ValueError(msg)


def read(path):
    rows = path.read_text(encoding="ascii").splitlines()
    require(rows and rows[0]==header, "header")
    groups = {}
    for line in rows[1:]:
        require(re.fullmatch(r"future(?:,-?[0-9]+){10}",line), "unexpected row")
        n,q,r,b,f,t,h,a,x,l = map(int,line.split(",")[1:])
        require(n in (16,32) and q in (0,64,512) and r in (0,1) and -3<=b<12, "fixture")
        pairs = groups.setdefault((n,q,r),{}).setdefault(b,[])
        require(len(pairs)<2 and f==((b+len(pairs))&1), "arm order")
        require(min(t,h)>0 and a>=0 and l==0 and (x>0 if f else x==0), "route")
        pairs.append((f,t*1000/h,a))
    require(len(groups)==12 and all(len(g)==15 and all(len(p)==2 for p in g.values())
                                  for g in groups.values()), "partial capture")
    return groups


def report(files):
    series = [read(p) for p in files]
    print("n prefix recent off_ms on_ms median_paired_reduction_pct wins pairs median_alloc_delta_B")
    for key in sorted(series[0]):
        times = [[],[]]
        delta, allocations = [], []
        for group in series:
            for block in range(12):
                off,on = sorted(group[key][block])
                for arm,ms,_ in (off,on):
                    times[arm].append(ms)
                delta.append(100*(1-on[1]/off[1]))
                allocations.append(on[2]-off[2])
        print(*key,*(round(median(t),3) for t in times),round(median(delta),2),
              sum(d>0 for d in delta),len(delta),median(allocations))


if __name__ == "__main__":
    for version in (40,41):
        for phase in ("pilot","final"):
            print(version,phase)
            report([data/f"{phase}{version}.csv"])
        check = runpy.run_path(str(Path(__file__).with_name("queue_stages.py")))["check"]
        with gzip.open(data/f"stages{version}.csv.gz","rt",encoding="ascii") as stream:
            rows = check(stream.read())
        print("attempts",len(rows),"injected",sum(bool(r["inject"]) for r in rows),
              "natural",sum(r["late"] for r in rows if not r["inject"]))
