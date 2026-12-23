"""Validate Linux queue captures and the anonymous metrics reader."""
import csv
import gzip
import itertools
from pathlib import Path
import runpy
from statistics import median
from tempfile import TemporaryDirectory

root = Path(__file__).resolve().parents[2]
data = root / "docs/bench-data/ra-100-dev17"
metrics = runpy.run_path(str(root/"tools/bench/collection_scope.py"))["metrics"]


def require(ok, message):
    if not ok:
        raise ValueError(message)


def check_reader():
    with TemporaryDirectory() as d:
        p = Path(d)/"metrics.csv"
        p.write_text("ri_live_passes\n2\n")
        require("live_queue" not in metrics(p), "legacy")
        header = ",".join("ri_"+k+"_"+bucket for bucket in ("empty","short","warm","long")
                          for k in ("fifo","future"))+"\n"
        p.write_text(header+"0,0,1,1,2,1,3,2\n0,0,9,0,2,0,3,0\n")
        q = metrics(p)["live_queue"]
        require(q["empty"]["future_pct"] is None and q["short"]["future_pct"] == 10
                and q["warm"]["future_pct"] == 25 and q["long"]["accepted"] == 6, "weighted")
        for text in ("ri_fifo_empty\n0\n", header+"0,1,1,0,2,1,3,2\n", header+"-1,0,1,0,2,1,3,2\n"):
            p.write_text(text)
            try:
                metrics(p)
            except ValueError:
                continue
            raise ValueError("accepted malformed window")


def check_interruption(version):
    with gzip.open(data/f"partial{version}.txt.gz","rt",encoding="ascii") as f:
        lines = f.read().splitlines()
    require(lines[-3]=="depth,32,31,0,1" and lines[-2].startswith("future,32,31,0,-3,1,")
            and lines[-2].endswith(",1") and "future route failure" in lines[-1],
            "unexpected interruption")


def check_capture(version, focus=False):
    name = "focus41" if focus else f"depth{version}"
    cases = itertools.product((16,32),(0,1,31,32,63,64,512),(0,1),(0,1))
    if focus:
        cases = [(32,63,a,1) for a in (0,1)]
    with gzip.open(data/f"{name}.csv.gz","rt",encoding="ascii") as f:
        rows = iter(csv.reader(f))
        require(next(rows) == "future,n,prefix,recent,block,fast,ticks,hz,bytes,adds,late".split(","), "header")
        print("version n prefix injected recent paired_reduction_pct wins allocated_delta_B")
        for n,q,a,r in cases:
            require(next(rows)==["depth",str(n),str(q),str(r),str(a)], "fixture order")
            delta, alloc = [], []
            for b in range(-3,12):
                arms = {}
                for step in range(2):
                    marker,*values = next(rows)
                    size,prefix,recent,block,fast,t,h,mem,adds,late = map(int,values)
                    require(marker=="future" and (size,prefix,recent,block,fast)==(n,q,r,b,(b+step)&1), "pair")
                    require(t>0 and h>0 and mem>=0 and late==0 and (adds>0 if fast else adds==0), "route")
                    arms[fast] = t/h,mem
                if b>=0:
                    delta.append(100*(1-arms[1][0]/arms[0][0]))
                    alloc.append(arms[1][1]-arms[0][1])
            print(version,n,q,a,r,round(median(delta),2),sum(x>0 for x in delta),median(alloc))
        require(next(rows,None) is None, "trailing data")


if __name__ == "__main__":
    check_reader()
    for version in (40,41):
        check_interruption(version)
        check_capture(version)
    check_capture(41, focus=True)
