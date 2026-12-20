"""Report inclusive time and allocation per game step for complete diagnostic windows."""
from pathlib import Path
import csv
from datetime import datetime,timedelta
import re
import runpy
import sys

here=Path(__file__).resolve().parent
data=here.parents[1]/"docs/bench-data/ra-100-dev3"
read=runpy.run_path(str(here/"check_100_dev3.py"))["records"]


def windows(tag):
    period=(data/(tag+"-period.txt")).read_text().splitlines()
    begin,end=map(datetime.fromisoformat,period[:2])
    metrics=read(tag+".csv")
    lines=(data/(tag+"-paths.txt")).read_text(encoding="utf-8").splitlines()
    subsystems=[s for s in lines if "Z subsystem timings (" in s]
    stages=[s for s in lines if "Z ItemLifecycle total " in s]
    if len(metrics)!=len(subsystems) or (stages and len(metrics)!=len(stages)):
        raise ValueError(tag+" timing rows")
    for i,(r,sub) in enumerate(zip(metrics,subsystems)):
        stop=datetime.fromisoformat(r["utc"])
        start=stop-timedelta(seconds=float(r["wall_s"]))
        if not (start>=begin and stop<=end):
            continue
        if abs((stop-datetime.fromisoformat(sub.split()[0])).total_seconds())>1:
            raise ValueError("unaligned window")
        steps=round(float(r["updates_per_s"])*float(r["wall_s"]))
        for name,count,avg,maximum,mib in re.findall(
                r"([\w.]+) calls=(\d+) avg_ms=([\d.]+) max_ms=([\d.]+) thread_allocated_mb=([\d.]+)",sub):
            yield (tag,r["utc"],steps,name,int(count),round(int(count)*float(avg)/steps,5),
                   round(float(mib)*1024/steps,4),maximum)
        if not stages:
            continue
        for name,count,ms,size in re.findall(r"(\w+)=(\d+)/([\d.]+)/(\d+)",stages[i]):
            yield (tag,r["utc"],steps,name,int(count),round(float(ms)/steps,5),round(int(size)/1024/steps,4),"")


if __name__=="__main__":
    tags=sys.argv[1:] or ["Profile3Crew","Profile3Map","Profile3Items"]
    with (data/"profile.csv").open("w",encoding="utf-8",newline="") as out:
        writer=csv.writer(out,lineterminator="\n")
        writer.writerow(("tag","utc","steps","scope","calls","ms_per_step","kib_per_step","max_call_ms"))
        for tag in tags:
            result=list(windows(tag))
            if not result:
                raise ValueError(tag+" no complete diagnostic windows")
            writer.writerows(result)
            print(tag,"windows",len({r[1] for r in result}))
            for scope in ("Character.UpdateAll","AIObjectiveManager.DoCurrentObjective","EnemyAIController.Update",
                          "PathFinder.FindPath","MapEntity.UpdateAll","itemLoop","queue","qItem","qRemove",
                          "qOnSpawned","PositionIntervalShortcut.TryBatch","NetEntityEventManager.Write"):
                selected=[row for row in result if row[3]==scope]
                if selected:
                    lo,hi=min(x[5] for x in selected),max(x[5] for x in selected)
                    print(f"  {scope}: {lo:.3f}..{hi:.3f} ms/step")
