"""Recompute 0.5.13 network results from the redacted dedicated-server traces."""
import csv
import math
import re
import sys
from datetime import datetime
from pathlib import Path
from statistics import mean, median

ROOT = Path(__file__).resolve().parents[2] / 'docs/bench-data/ra-0513'


def require(condition, message):
    if not condition:
        raise ValueError(message)


def read(name):
    return (ROOT / name).read_text(encoding='utf-8-sig').splitlines()


def table(name):
    return list(csv.DictReader(read(name+'.csv')))


def clients(name, n, build):
    metadata = read(name+'-build.txt')
    version = '0.5.12' if build.startswith('rc-0512-') else '0.5.13'
    require(len(metadata)==1 and f'version={version}; build=v11540-{build};' in metadata[0],
            'wrong build '+name)
    lines = read(name+'-clients.txt')
    active = [s for s in lines if ' last_error=' in s and ' ingame=0 ' not in s]
    require(active and f' ingame={n} ' in active[-1] and f' live={n} ' in active[-1],
            'missing clients '+name)
    require(all('disconnects=0 last_error=none' in s for s in lines if 'last_error=' in s),
            'disconnect '+name)
    rows = table(name)
    require(rows and all(r['mod']==version and r['role']=='server' and r['game']=='1.15.40.0' and r['profile']=='optimized' and
                int(r.get('batch_mismatches','0'))==0 for r in rows), 'unexpected metrics '+name)
    return rows


def aggregate(rows):
    metrics = ['avg_net_ms','p99_net_ms','alloc_mb_per_s','gc_pause_ms','avg_update_ms','sim_per_wall']
    return dict(windows=len(rows), **{k:round(mean(float(r[k]) for r in rows),5) for k in metrics})


def history(name, build):
    rows = clients(name,3,build)
    trace = read(name+'-visit0.txt')
    transitions = [s for s in trace if 'transition received=' in s]
    require(len(transitions)==1 and any(' live=1 ' in s for s in trace)
            and all('disconnects=0 last_error=none' in s for s in trace if 'last_error=' in s),name)
    frozen, received, first, elapsed = map(int,re.findall(r'\d+',transitions[0]))
    require(frozen==received and 32768 < frozen <= 65535 and
            f'[history] frozen={frozen} firstLive={first} pauseMs=0' in trace,name)
    require('[history] dropSegment=3 start=79 count=18' in trace,name+' loss injection')
    segments = table(name+'-visit0')
    last = 0
    lengths = []
    for i, r in enumerate(segments[:-1],1):
        end, start, count, discard, ack = map(int,r.values())
        require(end==frozen and (i==3)==bool(discard) and 1<=start<=start+count-1<=end,name)
        if i==3:
            require((start,count,discard)==(79,18,1),name+' discarded segment')
        if not discard and start<=last+1:
            last = max(last,start+count-1)
        require(ack==last,'non-consecutive ACK '+name)
        lengths.append(end+1-start)
    live = segments[-1]
    require(last==frozen and int(live['frozen'])==0 and int(live['start'])==first and
            int(live['discard'])==0 and int(live['count'])>0 and
            int(live['last'])==(first+int(live['count'])-1)%65536,name+' first live segment')
    logs = [s for s in read(name+'-network.txt') if 'NetworkIntegrity cursor=True' in s]
    require(len(logs)==len(rows),name+' diagnostic window count')
    windows = []
    previous = 0
    for s,r in zip(logs,rows):
        utc = datetime.fromisoformat(s.split()[0].replace('Z','+00:00'))
        when = datetime.fromisoformat(r['utc'].replace('Z','+00:00'))
        require(abs((utc-when).total_seconds())<1 and 'observerFailed=False' in s,name+' timestamps')
        counters = dict(re.findall(r'(\w+)=(\d+)',s))
        n = int(counters['starts'])
        if n>previous:
            windows.append(r)
        previous = n
    require(previous>=len(lengths) and int(counters['invalid'])==0,name+' cursor')
    # Reference counts are inferred from observed segment starts. The server
    # may also select an empty range without emitting a packet.
    refs = sum(lengths)
    if '0513' in build:
        require(int(counters['views'])==sum(x>=256 for x in lengths)
                and int(counters['candidates'])==sum(x for x in lengths if x>=256)
                and int(counters['snapshots'])==1 and int(counters['snapshotRefs'])==frozen,name+' view')
        refs = frozen+sum(x for x in lengths if x<256)
    return dict(frozen=frozen,segments=len(lengths),ms=elapsed,refs=refs, **aggregate(windows))


def pairs(name,n,build):
    clients(name,n,build)
    seq=table(name+'-pairs')
    require(len(seq)==640,name+' missing samples')
    costs={'A':[],'B':[]}
    work={'A':0,'B':0}
    delta=[]
    for i in range(0,len(seq),4):
        block=seq[i:i+4]
        require(''.join(r['mode'] for r in block) in ('ABBA','BAAB'),name+' order')
        for r in block:
            k=r['mode']
            hits,full,early=map(int,(r['hits'],r['computed'],r['early']))
            require(min(hits,full)>=0 and hits+full>0 and early==(hits if k=='B' else 0),name+' counters')
            costs[k].append(1000*int(r['ticks'])/int(r['frequency']))
            work[k]+=hits+full
        delta.append(mean(costs['B'][-2:])-mean(costs['A'][-2:]))
    def stat(k):
        x=sorted(costs[k])
        return [round(t,5) for t in (mean(x),median(x),x[math.ceil(.99*len(x))-1])]
    return dict(A=stat('A'),B=stat('B'),visits=work,blocks=len(delta),faster=sum(v<0 for v in delta),
                reduction=round(100*(1-mean(costs['B'])/mean(costs['A'])),2))


def fixed(name,build):
    rows=clients(name,8,build)
    # Exclude loading and the first 10 s window that includes 4,500-item creation.
    steady=[r for r in rows if int(r['items'])>=6000][1:]
    require(len(steady)==6 and all(9.9<=float(r['wall_s'])<=10.2 for r in steady),
            name+' settled windows')
    if name=='PosNewA':
        require(all(int(r['batch_visited'])>0 for r in steady),name+' batching inactive')
        end=read('PosNewA-teardown.txt')
        require(end[:2]==['end','exit'] and 'ingame=0' in end[-1] and
                'ServerShutdown' in end[-1],name+' missing shutdown record')
    return aggregate(steady)


def offline():
    for role in ('client','server'):
        require('success=True; errors=0' in read('dev3/'+role+'-compile.txt')[0],role+' compilation')
    lines=read("server-tests.txt")
    require(set(lines)<=set(read("dev3/server-eventtest.txt")),"server excerpt")
    require(any("56 byte" in line for line in lines) and any("128 x 320" in line for line in lines)
            and any("late foreign writer fallback OK" in line for line in lines),"server regressions")
    rows=[s.split(",") for s in lines if s.startswith("streambench,")]
    for size in ("36640","65063"):
        samples=[x for x in rows if x[1]==size]
        require(len(samples)==8 and len({x[7] for x in samples})==1 and all(x[4]=="128" for x in samples),
                "selection checksum")
        for mode in ("0","1"):
            group=[r for r in samples if r[3]==mode]
            require(len(group)==4,"ABBA sample count")
            print("selection",size,mode,"ms",round(median(float(x[5]) for x in group),5),
                  "bytes",median(int(x[6]) for x in group))
    client=read("client-tests.txt")
    require(set(client)<=set(read("dev3/client-smoke.txt")),"client excerpt")
    # Three traces had been exported when the client run completed.
    for path in (ROOT/(name+"-visit0.csv") for name in ("LongBaseA","LongBaseEdge","LongStreamA")):
        records=table(path.stem)
        expected=(f"{path.name} frozen={records[0]['frozen']} firstLive={records[-1]['start']} "
                  f"segments={len(records)} drops=1 liveLast={records[-1]['last']} dispatcher=ok")
        require(any(expected in line for line in client),"invalid replay "+path.name)


def main():
    offline()
    archived={}
    for name, build in [('LongBaseA','rc-0512-1'),('LongStreamA','dev-0513-1'),
                        ('LongBaseEdge','rc-0512-1'),('LongNewEdge','dev-0513-2')]:
        archived[name]=history(name,build)
        print(name,archived[name])
    for name,n,build in [('PairItems',8,'dev-0513-1'),('PairFire',8,'dev-0513-3')]:
        print(name,pairs(name,n,build))
    for name,build in [('PosBaseA','rc-0512-1'),('PosNewA','dev-0513-3')]:
        archived[name]=fixed(name,build)
        print(name,archived[name])
    for base,new,fields in [('PosBaseA','PosNewA',('avg_net_ms','p99_net_ms')),
                            ('LongBaseA','LongStreamA',('ms',)),
                            ('LongBaseEdge','LongNewEdge',('ms','alloc_mb_per_s'))]:
        for key in fields:
            print(base,new,key,'reduction %',round(100*(1-archived[new][key]/archived[base][key]),2))


if __name__=='__main__':
    if len(sys.argv)>1:
        ROOT=Path(sys.argv[1])
    main()
