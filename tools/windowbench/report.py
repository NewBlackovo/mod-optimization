"""Recompute paired time and current-thread allocation per operation."""
import csv
from statistics import median
import sys

for path in sys.argv[1:]:
    groups = {}
    with open(path,encoding="ascii") as stream:
        reader=csv.reader(stream)
        if next(reader)!=["case","block","arm","count","ticks","hz","bytes"]:
            raise ValueError("unexpected columns")
        for case, *cells in reader:
            b,a,n,t,h,m=map(int,cells)
            pair=groups.setdefault(case,{}).setdefault(b,[])
            if min(n,t,h)<=0 or m<0 or len(pair)>1 or a!=(b+len(pair))%2:
                raise ValueError("invalid sample")
            pair.append((a,t*1e9/h/n,m/n,n))
    if set(groups)!={"panel","csv","build1","build1024","coldEdit","tracked"}:
        raise ValueError("cases")
    print(path,"old_ns new_ns paired_saving_pct wins old_B new_B")
    for case,blocks in groups.items():
        if set(blocks)!=set(range(-4,16)) or any(len(p)!=2 or p[0][3]!=p[1][3] for p in blocks.values()):
            raise ValueError("incomplete pairs")
        pairs=[sorted(blocks[i]) for i in range(16)]
        saving=[100*(1-b[1]/a[1]) for a,b in pairs]
        def med(arm,col):
            return round(median(p[arm][col] for p in pairs),1)
        print(case,med(0,1),med(1,1),round(median(saving),2),sum(x>0 for x in saving),med(0,2),med(1,2))
