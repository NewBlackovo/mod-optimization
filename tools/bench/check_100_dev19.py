"""Check complete dev18/dev19 offline position wheel blocks; no player data."""
from collections import defaultdict
from pathlib import Path
from statistics import median
import csv

data = Path(__file__).resolve().parents[2]/"docs/bench-data/ra-100-dev19"
header = "arm,run,mode,n,size,block,iters,ticks,hz,bytes"


def check(path):
    groups = defaultdict(list)
    expected = set()
    for arm in ("old","new"):
        for run in range(2,8):
            for n in (16,32):
                for size in (64,1024,4096,4097):
                    for block in range(-3,12):
                        expected.add((arm,run,"wheelbench",n,size,block))
                if run>=6:
                    for block in range(-4,12):
                        expected.add((arm,run,"steadybench",n,1024,block))
    with path.open(encoding="ascii") as stream:
        reader = csv.reader(stream)
        if next(reader)!=header.split(","):
            raise ValueError("header")
        for arm,run,mode,*values in reader:
            n,size,block,iters,ticks,hz,alloc = map(int,values)
            run = int(run)
            key = arm,run,mode,n,size,block
            count = 1 if mode=="steadybench" else {64:64,1024:12,4096:4,4097:4}[size]
            if key not in expected or iters!=count or min(ticks,hz)<=0 or alloc<0:
                raise ValueError(key)
            expected.remove(key)
            if block>=0:
                groups[mode,n,size,arm,run].append((ticks*1e6/hz/iters,alloc/iters))
    if expected:
        raise ValueError(f"missing {len(expected)} rows")
    return groups


def report(g):
    print("mode peers items runs old_us new_us reduction_pct faster old_B new_B")
    for runs in (range(2,6),range(6,8)):
        for mode,n,size in sorted({k[:3] for k in g if k[4] in runs}):
            def samples(arm,col):
                return [median(x[col] for x in g[mode,n,size,arm,i]) for i in runs]
            a,b = samples("old",0),samples("new",0)
            print(mode,n,size,len(runs),round(median(a),2),round(median(b),2),
                  round(100*(1-median(b)/median(a)),2),sum(y<x for x,y in zip(a,b)),
                  median(samples("old",1)),median(samples("new",1)))


if __name__=="__main__":
    report(check(data/"blocks.csv"))
