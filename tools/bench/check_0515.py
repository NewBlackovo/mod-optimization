"""Reproduce 0.5.15 timing and paired results. Python 3.11+, standard library only."""
from datetime import datetime, timedelta
from pathlib import Path
from statistics import fmean, median
from collections import Counter
import csv
import random
import re
import sys

root = Path(__file__).resolve().parents[2]/"docs/bench-data/ra-0515"


def lines(name):
    return (root/name).read_text(encoding="utf-8-sig").splitlines()


def require(condition, msg):
    if not condition:
        raise ValueError(msg)


def pairs(tag, n):
    data = list(csv.DictReader(lines(tag+"-pairs.csv")))
    require(len(data)==600 and all(int(r["clients"])==n and int(r["ticks"])>0 for r in data), tag+" recipients")
    for r in data:
        if r["mode"] in "ADE":
            require(int(r["wheel"])==0, tag+" wrong wheel mode")
        if r["mode"] in "ABC":
            require(int(r["hits"])==0, tag+" wrong stream mode")
        if r["mode"] not in "EF":
            require(int(r["direct"])==0, tag+" wrong range mode")
    modes = "ABCDEF"
    def ms(r):
        return int(r["ticks"])*1000/int(r["frequency"])
    blocks=[]
    for i in range(0,len(data),12):
        chunk=data[i:i+12]
        seq="".join(r["mode"] for r in chunk)
        require(Counter(seq[:6])==Counter(modes) and seq==seq[::-1],tag+" balance")
        blocks.append({k:fmean(ms(r) for r in chunk if r["mode"]==k) for k in modes})
    values={}
    for k in modes:
        part=[r for r in data if r["mode"]==k]
        measures=[ms(r) for r in part]
        t=values[k]=dict(mean=fmean(measures),med=median(measures),p99=sorted(measures)[98],peak=max(measures))
        for col in ("visits","hits","direct","wheel"):
            t[col]=sum(int(r[col]) for r in part)
        if k in "BCF":
            require(t["wheel"]>0,tag+" scheduler inactive")
        if k in "DEF":
            require(t["hits"]>0,tag+" stream inactive")
        if k in "EF":
            require(t["direct"]>0,tag+" contiguous write inactive")
        print(tag,k,*(f"{key}={v:.4f}" if isinstance(v,float) else f"{key}={v}" for key,v in t.items()))
    rng=random.Random(515)
    result={}
    for a,b in ("AF","AB","BC","AC","AD","DE","AE","CF","EF"):
        def saving(sample):
            return 100*(1-sum(block[b] for block in sample)/sum(block[a] for block in sample))
        draws=sorted(saving(rng.choices(blocks,k=len(blocks))) for _ in range(5000))
        loo=[saving(blocks[:i]+blocks[i+1:]) for i in range(len(blocks))]
        stats=dict(avg=saving(blocks),mid=100*(1-values[b]["med"]/values[a]["med"]),
                   low=draws[125],high=draws[4874],wins=sum(bk[b]<bk[a] for bk in blocks),
                   minimum=min(loo),maximum=max(loo))
        result[a+b]=stats
        print(tag,a+b,*(f"{k}={v:.2f}" for k,v in stats.items()))
    return dict(values=values,changes=result,blocks=blocks)


def run(tag):
    start,stop,n,num=lines(tag+"-period.txt")
    begin=datetime.fromisoformat(start)
    end=datetime.fromisoformat(stop)
    samples=lines(tag+"-clients.txt")
    require(len(samples)==int(num) and f" live={n} " in samples[-1] and
            all("disconnects=0 last_error=none" in s for s in samples),tag+" clients")
    scene=lines(tag+"-scene.txt")
    for key,word in (("Mix","fire: 155/s,"),("Mix","loose: queued 4500 "),("Loose","loose: queued 8000 "),
                     ("Fire","fire: 220/s,")):
        if key in tag:
            require(any(word in l for l in scene),tag+" load")
    rows=list(csv.DictReader(lines(tag+".csv")))
    verify=tag.startswith("Verify")
    build="0514-2" if tag.startswith(("Old","Repeat")) else ("0515-"+str("ABCDE".index(tag[-1])+1) if verify else
            "0515-4" if tag.startswith(("New15Mix","Switch15Mix")) else "0515-5")
    meta,=lines(tag+"-build.txt")
    require("v11540-dev-"+build+";" in meta and "game=1.15.40.0;" in meta,tag+" build")
    def total(k,group):
        return sum(int(r.get(k,0)) for r in group)
    for k in ("es_mismatch","lw_mismatch","ri_mismatch","batch_mismatches"):
        require(total(k,rows)==0,tag+" "+k)
    if verify:
        require(int(n)==(16 if tag=="Verify15B" else 32),tag+" verification clients")
        require(any(("fire: 220/s," if tag=="Verify15B" else "fire: 155/s,") in l for l in scene),tag+" verification load")
        status,=lines(tag+"-install.txt")
        expect=build in ("0515-4","0515-5")
        require(("preflight installed" if expect else "not installed: HarmonyException") in status,tag+" hooks")
        v={key:total(key,rows) for key in ("ri_checked","pw_limit","es_checked","es_hits","es_direct","ri_vector")}
        print(tag,v)
        if build in ("0515-4","0515-5"):
            require(v["pw_limit"]==0 and min(v["ri_checked"],v["es_checked"],v["es_direct"])>0,tag+" validation")
        if build=="0515-5":
            require(v["ri_vector"]>0,tag+" vector validation")
        return v
    require(total("ri_checked",rows)+total("lw_checked",rows)+total("es_checked",rows)==0,tag+" timing verification")
    if build=="0515-5":
        require(total("ri_vector",rows)>0 and total("pw_limit",rows)==0,tag+" vector path")
    if tag.startswith(("Switch","Final")):
        return pairs(tag,int(n))
    keep=[r for r in rows if begin+timedelta(seconds=10+float(r["wall_s"]))<=datetime.fromisoformat(r["utc"])<=end]
    require(len(keep)>=3,tag+" coverage")
    stats={"windows":len(keep)}
    for k in ("avg_net_ms","p99_net_ms","net_ms_per_s","avg_update_ms","sim_per_wall","updates_per_s",
              "alloc_mb_per_s","items","working_set_mb","gc_pause_ms"):
        stats[k]=fmean(float(r[k]) for r in keep)
    for k in ("ri_clients","ri_stamps","ri_visits","ri_fallback","batch_visited","pw_boot","pw_partial",
              "ri_vector","ri_sleep","pw_passes","pw_avoided","pw_limit","pw_refused","pw_rebuilds","es_built","es_hits","es_records","es_blocks","es_direct","es_full","es_bytes","es_overflow"):
        stats[k]=total(k,keep)
    if build in ("0515-4","0515-5"):
        require(stats["pw_passes"]>0 and stats["pw_limit"]==0,tag+" wheel")
        if "Loose" not in tag:
            require(stats["es_hits"]>0,tag+" stream")
    stats["events"]=int(re.search(r"events=(\d+)",samples[-1])[1])
    print(tag,*(f"{k}={v:.4f}" if isinstance(v,float) else f"{k}={v}" for k,v in stats.items()))
    return stats



def wire():
    raw=list(csv.DictReader(lines("dev5/wire.csv")))
    require(len(raw)==3000,"wire length")
    result={}
    for peers in (16,32):
        for events in (2,8,32,96,128):
            part=[r for r in raw if int(r["peers"])==peers and int(r["events"])==events]
            require(len(part)==300 and len(set(r["packet_bytes"] for r in part))==1,"wire size")
            t=result[peers,events]={"sent":int(part[0]["sent"])}
            require(all(int(r["sent"])==min(103,events) for r in part),"native prefix")
            def cost(r):
                return 1e6*int(r["ticks"])/int(r["frequency"])/int(r["rounds"])
            blocks=[]
            for i in range(0,300,6):
                b=part[i:i+6]
                modes="".join(r["mode"] for r in b)
                require(sorted(modes[:3])==list("ABC") and modes==modes[::-1] and
                        all(int(r["block"])==i//6 and int(r["rounds"])==4 and cost(r)>0 for r in b),"wire balance")
                blocks.append({k:fmean(cost(r) for r in b if r["mode"]==k) for k in "ABC"})
            for k in "ABC":
                samples=[r for r in part if r["mode"]==k]
                t[k]=dict(med=median(map(cost,samples)),mean=fmean(map(cost,samples)),
                          alloc=median(int(r["allocated"])/int(r["rounds"]) for r in samples))
            t["wins"]=sum(b["C"]<b["A"] for b in blocks)
            print("wire",peers,events,*(f"{k}={t[k]['med']:.2f}us/{t[k]['alloc']:.0f}B" for k in "ABC"),
                  f"wins={t['wins']}/50")
    return result

if __name__=="__main__":
    if not sys.argv[1:] and (root/"dev5/wire.csv").exists():
        wire()
    tags=sys.argv[1:] or sorted(p.name[:-11] for p in root.glob("*-period.txt"))
    output={tag:run(tag) for tag in tags}
    for group in ("Mix16","Mix32","Loose32","Fire32"):
        candidate=("Dev15" if group.startswith("Mix") else "New15")+group
        if "Old15"+group in output and candidate in output:
            a,b=output["Old15"+group],output[candidate]
            print(group,"change %",*(f"{k}={(b[k]/a[k]-1)*100:.2f}" for k in
                  ("avg_net_ms","p99_net_ms","avg_update_ms","updates_per_s","alloc_mb_per_s","ri_visits")))
            if "Repeat15"+group in output:
                repeat=output["Repeat15"+group]
                print(group,"vs repeat %",*(f"{k}={(b[k]/repeat[k]-1)*100:.2f}" for k in
                      ("avg_net_ms","p99_net_ms","avg_update_ms","updates_per_s","alloc_mb_per_s","ri_visits")))
