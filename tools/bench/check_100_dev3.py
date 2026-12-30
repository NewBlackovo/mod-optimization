"""Integrity checks for the dev3 loopback archive. Requires only Python 3.11+."""
from pathlib import Path
from hashlib import sha256
from zipfile import ZipFile
import csv
import json
import re
import sys
import runpy

HERE=Path(__file__).resolve().parent
ROOT=HERE.parents[1]
DATA=ROOT/"docs/bench-data/ra-100-dev3"
compare=runpy.run_path(str(HERE/"compare_100_dev3.py"))


def require(ok,label):
    if not ok:
        raise ValueError(label)


def records(name):
    result=[]
    for parts in csv.reader((DATA/name).read_text(encoding="utf-8-sig").splitlines()):
        if parts and parts[0]=="utc":
            header=parts
        elif parts:
            require(len(header)==len(parts),"column mismatch "+name)
            result.append(dict(zip(header,parts)))
    require(result,"missing rows "+name)
    return result


def source_digest(entries):
    digest=sha256()
    for name,content in sorted(entries, key=lambda pair:pair[0].lower()):
        digest.update(name.encode("utf-8")+b"\0")
        digest.update(sha256(content.replace(b"\r\n",b"\n")).digest())
    return digest.hexdigest()


def source_id(source):
    return source_digest((f.relative_to(source).as_posix(), f.read_bytes()) for f in source.rglob("*.cs"))


def legacy():
    source=ROOT/"ReboundGuard/CSharp"
    fixture=json.loads((DATA/"legacy.json").read_text(encoding="utf-8"))
    def shared(name): return (source/"Shared"/(name+".cs")).read_text(encoding="utf-8-sig")
    settings=dict(re.findall(r"public static (?:bool|int|string) (\w+)\s*=\s*([^;]+);",shared("Settings")))
    # Preserve the historical fixture and check both ends of the RC3 preset migration.
    enabled={"LabPendingPrefix","GuardLateHistory","GuardStalledJoin",
             "LabPositionEarlyOut","LabPositionUnrecorded"}
    for key in enabled:
        require(fixture["defaults"].get(key)=="false","unexpected dev2 preset "+key)
    for key,value in fixture["defaults"].items():
        expected="true" if key in enabled else value
        require(settings.get(key)==expected,"unexpected current default "+key)
    names=re.findall(r'new Feature\("([^"]+)"', shared("StatusReport"))
    original=fixture["switch_names"].copy()
    original.insert(original.index("位置同步队列索引")+1,"物品生成同步顺序修复")
    require(names[:len(original)]==original,"legacy menu order")
    entries=dict(re.findall(r'new Feature\("([^"]+)", "[^"]+", (.+)\),', shared("StatusReport")))
    for name,value in fixture["bindings"].items():
        require(entries.get(name)==value,"legacy switch binding "+name)
    off=shared("SettingsOverrides").split("Optimizations =",1)[1].split("};",1)[0]
    keys=re.findall(r'nameof\(Settings\.(\w+)\)',off)
    for key in fixture["optimization_names"]+["FixItemSpawnEventOrder","IndexEntityIds","IndexItemAttributes","IndexPathFrontier",
                                               "ShareVerifiedRemovals","ClassifyLiveRecipients","ReuseSpawnFields"]:
        require(keys.count(key)==1,"baseline toggle "+key)
    for key in fixture["installers"]:
        require(f'TryInstall("{key}"' in shared("Plugin"),"legacy installer "+key)
    require(settings["TrustNetworkWriters"]=="false","explicit network trust")
    print("dev2 defaults",len(fixture["defaults"]),"switches",len(original),"source",source_id(source))


def mixed(tag):
    rows=records(tag+".csv")
    def total(k): return sum(int(r[k]) for r in rows)
    for k in ("ri_mismatch","batch_mismatches","es_mismatch","lw_mismatch"):
        require(total(k)==0,tag+" "+k)
    for k in ("ri_checked","lw_checked","es_checked","ev_mixed_removes","ri_live_passes"):
        require(total(k)>0,tag+" empty check "+k)
    require(total("pw_refused")>0 and total("pw_passes")==0,tag+" timestamp trust")
    status=(DATA/(tag+"-status.txt")).read_text(encoding="utf-8")
    require("LocalMods/TSM/Lua/Autorun/" in status and "LocalMods/PerfFix/Lua/Autorun/" in status,
            tag+" missing mod")
    require("package audit:" in status and "[验证失败停用]" not in status,tag+" health")
    print(tag,*(f"{k}={total(k)}" for k in ("ri_checked","lw_checked","es_checked","ev_mixed_removes")))


def history():
    tag = "Long3Pair"
    def read(file):
        return (DATA/(tag+file)).read_text(encoding="utf-8-sig")
    require("v11540-dev-1000-3" in read("-build.txt") and "history target reached" in read("-scene.txt"),"history load")
    checks = [s for s in read("-network.txt").splitlines() if "NetworkIntegrity cursor=" in s]
    require(checks and all("invalid=0 restarts=0" in s and "observerFailed=False" in s for s in checks),"observer")
    data=records(tag+".csv")
    for key in ("effect_history_hits","ev_deferred","effect_liveview_hits"):
        require(sum(int(row[key]) for row in data)>0,key)
    require(all(int(v)==0 for row in data for k,v in row.items() if "mismatch" in k or k.endswith("_failed")),"history differences")
    main=read("-clients.txt")
    require("live=3 " in main,"initial peers")
    replay=read("-replay.txt").splitlines()
    require(len(replay)==2,"visitor replay count")
    for visitor in range(2):
        key=f"-visit{visitor}"
        trace=read(key+".txt")
        require(all("disconnects=0 last_error=none" in s for s in (main+trace).splitlines() if "last_error=" in s),key)
        frozen,first=map(int,re.search(r"\[history\] frozen=(\d+) firstLive=(\d+)",trace).groups())
        require(64950<=frozen<=65535 and "live=1 " in trace and
                f"transition received={frozen} expected={frozen} firstLive={first} " in trace,"transition "+key)
        segments=list(csv.DictReader(read(key+".csv").splitlines()))
        last=0
        for i,row in enumerate(segments):
            n,start,count,discard,ack=(int(row[k]) for k in ("frozen","start","count","discard","last"))
            if i==len(segments)-1:
                require(n==0 and last==frozen,"premature live data "+key)
                last=(first-1)%65536
            else:
                require(n==frozen,"unstable history prefix "+key)
            require(discard==int(visitor==0 and i==2),"drop position")
            if not discard:
                for event in range(start,start+count):
                    if event%65536==(last+1)%65536:
                        last=event%65536
            require(last==ack,f"{key} segment {i} incorrect progress")
        require(replay[visitor]==(f"ClientEventReceive: {tag}{key}.csv frozen={frozen} firstLive={first} "
                f"segments={len(segments)} drops={1-visitor} liveLast={last} dispatcher=ok"),"client dispatch "+key)
        print(replay[visitor])


def sessions():
    digests={r["snapshot"]:r["source_sha256"] for r in csv.DictReader((DATA/"snapshots.csv").open(encoding="ascii"))}
    for tag,snapshot in (("Long3Pair","d"),("Verify3Reconnect","e"),("Mixed3After","d"),
                         ("Profile3Map","d"),("Profile3Items","d"),("D2RepeatDense","dev2")):
        require((DATA/(tag+"-source.sha256")).read_text().strip()==digests[snapshot],tag+" source")
    for role in ("server","client"):
        proof=(DATA/("verify-"+role+".txt")).read_text(encoding="utf-8")
        for piece in (role.upper()+": success=True; errors=0","dev2 late competing patches and teardown passed",
                      "PASS native paths","20007 native comparisons","194 native comparisons",
                      "18006 native comparisons","1280 independent results passed"):
            require(piece in proof,role+" missing "+piece)
    data=records("Verify3Reconnect.csv")
    for key in ("ri_checked","lw_checked","es_checked"):
        require(sum(int(row[key]) for row in data)>0,key+" reconnect")
    require(all(int(v)==0 for row in data for k,v in row.items() if "mismatch" in k or k.endswith("_failed")),"reconnect differences")
    for i in range(2):
        visit=(DATA/f"Verify3Reconnect-visit{i}.txt").read_text(encoding="utf-8")
        require(re.search(r"transition received=([1-9]\d*) expected=\1 ",visit) and "live=1 " in visit and
                all("disconnects=0 last_error=none" in s for s in visit.splitlines() if "last_error=" in s),"rejoin")
    lib=runpy.run_path(str(HERE.parent/"retention3check/rounds.py"))
    archive=list(csv.DictReader((DATA/"retention_rounds.csv").open(encoding="ascii")))
    require(len(archive)==36,"retention archive count")
    for i,(tag,name,snapshot) in enumerate((("W2","baseline","dev2"),("W3","candidate","b"))):
        require((DATA/tag/"source.sha256").read_text().strip()==digests[snapshot],tag+" retention source")
        rows=lib["read_rounds"](DATA/tag,name)
        require(len(rows)==18 and all(r["bots"]==2 and r["endpoints"]>0 for r in rows),tag+" retention rounds")
        for j,row in enumerate(rows):
            for k,v in row.items():
                expected="" if v is None else str(round(v,5) if isinstance(v,float) else v)
                require(archive[18*i+j][k]==expected,tag+" retention round "+str(j+1)+" "+k)
    require(rows[-1]["ret_old_after_gen2"]==68 and rows[-1]["ret_old_alive_after_gen2"]==0,"old references")
    print("reconnection, both compilers, dev2 regressions and two 18-round runs passed")


def paired_checks():
    package=ROOT/"release/RuntimeAccelerator-1.0.0-dev3.zip"
    current=next(r for r in csv.DictReader((DATA/"snapshots.csv").open(encoding="ascii")) if r["snapshot"]=="e")
    require(sha256(package.read_bytes()).hexdigest()==current["zip_sha256"],"packaged archive")
    # Validate snapshot e against the code shipped in that ZIP on every branch.
    prefix="Runtime Accelerator 1.0.0-dev3/CSharp/"
    with ZipFile(package) as archive:
        digest=source_digest((p[len(prefix):],archive.read(p)) for p in archive.namelist()
                             if p.startswith(prefix) and p.endswith(".cs"))
    require(digest==current["source_sha256"],"dev3 archive source version")
    source=ROOT/"ReboundGuard/CSharp"
    if 'BuildLabel = "v11540-dev-1000-3"' in (source/"Shared/Plugin.cs").read_text(encoding="utf-8-sig"):
        require(source_id(source)==digest,"dev3 working source version")
    read=runpy.run_path(str(HERE/"dev3_pairs.py"))["read"]
    table=list(csv.DictReader((DATA/"pairs.csv").open(encoding="ascii")))
    require(len(table)==96,"paired summary length")
    for n in (16,32):
        (filename,)=DATA.glob(f"Pair3Crew{n}*-steady.txt")
        tag=filename.name.removesuffix("-steady.txt")
        require((DATA/(tag+"-source.sha256")).read_text().strip()==current["source_sha256"],tag+" package")
        activation=(DATA/(tag+"-activation.txt")).read_text().splitlines()
        expected=["[step-pairs] "+k+" installed=True" for k in ("EntityIdPrefix","PathFrontier","ItemXmlLookup")]
        require(activation==expected+["[step-pairs] started","[step-pairs] done"],tag+" activation")
        status=(DATA/(tag+"-status.txt")).read_text(encoding="utf-8")
        require("[验证失败停用]" not in status,tag+" verification failure")
        for method in ("位置索引","单条载荷","连续流","实体编号","构造属性","寻路"):
            require(re.search(method+r" 开关=1 安装=1 .* 累计 [1-9]\d*/",status),tag+" inactive "+method)
        paired=[row for row in table if row["run"]==tag]
        require(len(paired)==48,"missing paired periods")
        for actual,archived in zip(read(tag),paired):
            for k,v in actual.items():
                require(archived[k]==str(round(v,6) if isinstance(v,float) else v),tag+" paired calculation "+k)
        print(tag,"48 full ABBA periods and live hits verified")


def main():
    legacy()
    runs=list(csv.DictReader((DATA/"runs.csv").open(encoding="utf-8")))
    require(len({r["tag"] for r in runs})==len(runs),"duplicated run")
    names={r["tag"] for r in runs}
    for tag in ("D2A16","D2B32","D2Dense","D3A16","D3A32","D3ADense",
                "D3BDense","D3B16","D3B32","D2C32","D2C16","D2RepeatDense"):
        require(tag in names,"missing "+tag)
    for archived in runs:
        tag=archived["tag"]
        result,_=compare["summarize"](tag)
        for key,v in result.items():
            if isinstance(v,float):
                require(abs(float(archived[key])-v)<0.000006,tag+" stale "+key)
            else:
                require(archived[key]==str(v),tag+" stale "+key)
        if result["workload"]=="dense":
            require(result["created"]==8458,tag+" workload")
        if result["peers"]==32:
            require(result["roster_over_limit"]==result["packet_warnings"],tag+" other packet warning")
    print("validated runs",len(runs))
    mixed("Mixed3Before")
    mixed("Mixed3After")
    history()
    sessions()
    paired_checks()
    for file in DATA.glob("*-source.sha256"):
        require(re.fullmatch("[0-9a-f]{64}",file.read_text().strip()),file.name)
    for file in DATA.rglob("*"):
        if file.is_file():
            content=file.read_text(encoding="utf-8-sig")
            require(not re.search(r"(?i)(?:[a-z]:[\\/]|users[\\/]|76561\d{12}|(?:\d{1,3}\.){3}\d{1,3}:\d+)",content),
                    "review local details "+str(file))
    print("archive checks passed")


if __name__=="__main__":
    main()
