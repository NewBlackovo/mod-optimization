"""Build a searchable standalone RA benchmark atlas with original files and SHA-256 hashes."""
import base64
import csv
import hashlib
import io
import json
from pathlib import Path
from contextlib import redirect_stdout
import re
import runpy
import sys

root=Path(__file__).resolve().parents[2]
docs=root/"docs"
bench=docs/"bench-data"
cases=[]
library=[]
groups=[
    ("0.4.2","初次专服验证","LuaCs 事件与内存回收","首批可核对的专服记录只有一组优化局，平均值与尾部变化要分开看。"),
    ("0.4.4","压力矩阵","生物、AI、病症与射弹","桌面、云端和长时场景分别保存。运行条件不同，不合并计算。"),
    ("0.4.5","战役加载","升级判定、实体加载与缓存","比较新战役、离站、对接和存档加载。单位为秒。"),
    ("0.4.7","多人联机","序列化、短队列与多人负载","含 32 端与画皮场景。短队列建索引的额外开销也有记录。"),
    ("0.4.8","客户端与本机服","客户端分配、帧间隔与 GC","原始报告附有 0.4.9 和 0.4.10 的追踪。缺少独立对照的版本不补算百分比。"),
    ("0.4.11","刚体与滞后","活动刚体和确认滞后","分别对照开关。见 0.4.7 多人报告的补充章节。"),
    ("0.4.12","射弹风暴","刚体、物品同步与事件索引","极端压力组，8 个协议客户端。不能外推至一般战役。"),
    ("0.5.10","实服追踪","17 轮实服与第 10、14 轮卡顿","现场观察没有配对基线，不计算优化降幅。"),
    ("0.5.11","兼容回归","插件释放与客户端历史接收","兼容和故障注入以通过条件为准，数值变化不折算帧率。"),
    ("0.5.12","长历史修复","历史索引、晚加入和丢段测试","包含未采用的实验、半区问题复现及 RC1 边界。"),
    ("0.5.13","同步批处理","位置批处理与历史写包","区分 dev2 追赶测试和 dev3 位置测试。"),
    ("0.5.14","共享候选","接收者索引、同艇分组与事件模板","独立开服波动明显。32 人旧路径有一次 770.97 ms 尖峰。"),
    ("0.5.15","到期调度","时间轮、距离位图和事件区间","分别呈现开发构建和旧包。统计完整窗口与同局区块，不剔除慢帧。")
]
folders={"stress-0.4.4":"0.4.4","campaign-load-0.4.5":"0.4.5","multiplayer-0.4.7":"0.4.7",
 "client-ab-0.4.8":"0.4.8","bodies-0.4.11":"0.4.11","stuck-0.4.11":"0.4.11","projectiles-0.4.12":"0.4.12",
 "server-session-0510":"0.5.10","round-spikes-10-14":"0.5.10","client-history-11540":"0.5.11",
 "audit-0511":"0.5.11","ra-0512":"0.5.12","ra-0513":"0.5.13","ra-0514":"0.5.14","ra-0515":"0.5.15"}
def version(p):
    if p.is_relative_to(bench):
        rel=p.relative_to(bench)
        return "0.4.2" if len(rel.parts)==1 else folders[rel.parts[0]]
    if "spikes" in p.name or "session" in p.name:return "0.5.10"
    if "late-history" in p.name or "0511" in p.name:return "0.5.11"
    if "0512" in p.name:return "0.5.12"
    if "客户端AB测试指引" in p.name:return "0.4.8"
    return next((v for v,*_ in reversed(groups) if v in p.name),"参考")
files=sorted([p for p in bench.rglob("*") if p.is_file()]+list(docs.glob("*.md")))
for p in files:
    raw=p.read_bytes().replace(b"\r\n",b"\n")
    s=raw.decode("utf-8-sig")
    if re.search(r"(?i)\b[a-z]:[\\/]|users[\\/]|76561[0-9]{8}|github_pat_|ghp_[a-z0-9]{30}|BEGIN [A-Z ]*PRIVATE KEY|(?:\d{1,3}\.){3}\d{1,3}:\d+",s):
        raise ValueError("Review "+p.name)
    library.append(dict(path=p.relative_to(docs).as_posix(),v=version(p),size=len(raw),
        sha=hashlib.sha256(raw).hexdigest(),body=base64.b64encode(raw).decode("ascii")))

from_path={p["path"]:p for p in library}


def report(needle):
    return next(p for p in from_path if p.endswith(".md") and needle in p)


def add(v, kind, scene, metric, unit, a, b, src, note="", up=False):
    sources=src if isinstance(src,list) else [src]
    if not all(s in from_path for s in sources):
        raise ValueError(sources)
    if a is not None and not a and not b:
        return
    saving=None if not a or b is None else (b/a-1)*(100 if up else -100)
    cases.append(dict(v=v,kind=kind,scene=scene,metric=metric,unit=unit,a=a,b=b,src=sources,
                      note=note,up=up,pct=saving))


spec={
    "avg_update_ms":("模拟","模拟步均值","ms"),
    "p99_update_ms":("模拟","模拟步 P99","ms"),
    "avg_net_ms":("网络","网络更新均值","ms"),
    "net_ms_per_s":("网络","每秒网络耗时","ms/s"),
    "alloc_mb_per_s":("内存","分配速率","MB/s"),
    "gc_pause_ms":("内存","每窗 GC 暂停","ms"),
    "sim_per_wall":("模拟","模拟时间 / 墙钟","倍"),
}
labels=dict(creatures="生物",humans="人类",afflictions="病症",projectiles="射弹",mixed="混合",
            mpfin="32 端",husk="画皮",q32="短队列索引",bodyab="大量刚体",lagab="确认滞后")
platform=dict(summary_long="长时",summary_desktop="桌面",summary_cloud="云端")
for p in sorted(bench.rglob("*.json")):
    obj=json.loads(p.read_text("utf-8-sig"))
    if "baseline" in obj:
        obj={"专服":obj}
    for k,group in obj.items():
        x,y=next((a,b) for a,b in (("base","opt"),("off","on"),("baseline","optimized")) if a in group)
        a,b=group[x],group[y]
        for field,metric in spec.items():
            if field not in a or field not in b:
                continue
            size="runs" if "runs" in a else "windows"
            note=f"{x} → {y} · {a[size]} / {b[size]} {'局' if size=='runs' else '窗'} · 按原汇总"
            scene=(platform.get(p.stem,"")+" "+labels.get(k,k)).strip()
            add(version(p),metric[0],scene,*metric[1:],a[field],b[field],p.relative_to(docs).as_posix(),
                note,field=="sim_per_wall")

for scene,a,b in (("新战役",10.50,7.97),("离站",21.66,18.05),("对接",25.69,23.57),("读档进巡回",23.79,17.93)):
    add("0.4.5","加载",scene,"等待时间","秒",a,b,report("0.4.5"),"叠加压力场景")
for kind,scene,key,unit,a,b in (
    ("模拟","客户端","平均帧率","FPS",222,218),("模拟","客户端","帧间隔 P99","ms",12.3,12.4),
    ("模拟","客户端","游戏逻辑","ms",5.33,5.34),("内存","客户端","分配速率","MB/s",75.3,59.7),
    ("内存","客户端","GC 暂停","ms/10s",62.8,51),("模拟","本机服","每步耗时","ms",6.73,6.51),
    ("模拟","本机服","最慢帧","ms",14.1,12.5),("内存","本机服","分配速率","MB/s",41.1,20.9),
    ("内存","本机服","GC 暂停","ms/10s",60.6,32.2)):
    add("0.4.8",kind,scene,key,unit,a,b,report("0.4.8"),"原版 → 开启",unit=="FPS")
add("0.4.12","网络","射弹风暴","网络更新","ms",406,19,report("0.4.12"),"极端压力，8 个协议端")
add("0.4.12","模拟","射弹风暴","模拟步","ms",72,64,report("0.4.12"),"极端压力，8 个协议端")
for name,num,unit in (("平均步时的窗口中位数",1.8905,"ms"),("窗口 P99 的中位数",4.6193,"ms"),("超过 50 ms 的模拟步",23,"次")):
    add("0.5.10","模拟","实服 · 882 个游玩窗",name,unit,None,num,report("server-session"),"17 轮 · 缺少同场开关对照")
add("0.5.11","历史","迟到历史段","实时接收进度","ID",None,103,report("client-late"),"DLL 回放，原版倒退至 99，守卫开启后连续到 103")
add("0.5.11","验证","穿戴视图","差分检查","例",None,54924,report("client-late"),"零不符，详情含故障注入与适用范围")
for k,m,u,x,y in (("模拟","模拟步均值","ms",12.2942,11.8609),("模拟","窗 P99","ms",25.22,25.26),("网络","网络时间","ms/s",125.07,123.07)):
    add("0.5.12",k,"4 端 · 积压清理实验",m,u,x,y,report("RA-0.5.12"),"0.5.11 → dev1 · 每模拟秒 65 发")
for size,x,y,u,w in ((32,.1472,.0459,.1192,.1124),(1024,4.7475,.0643,2.5065,.0583),(11684,32.2536,.1718,24.7223,.0611)):
    add("0.5.12","历史",f"待发 {size:,} 项","查询","µs",x,y,report("RA-0.5.12"),"微基准 · 线性 → 索引 · 单次中位")
    add("0.5.12","历史",f"待发 {size:,} 项","无过期项清理","µs",u,w,report("RA-0.5.12"),"微基准 · 扫描 → 前缀实验，32 项仍扫描")
add("0.5.13","网络","8 端 · 位置批处理","网络更新均值","ms",1.703,1.434,report("RA-0.5.13"),"同局关 → 开 · 每模拟秒 155 枚")
add("0.5.13","网络","8 端 · 位置批处理","网络 P99","ms",7.162,5.336,report("RA-0.5.13"),"同局关 → 开")
add("0.5.13","历史","约 6.5 万条历史","加入追赶","秒",37.031,32.968,report("RA-0.5.13"),"dev2 · 两局冻结量不同，65,185 / 65,057")

add("0.4.12","模拟","射弹风暴","实际更新频率","次/s",2.2,12.5,report("0.4.12"),"两侧均低于实时速率",True)
for label,a,b,x,y in (("Pair1 · 6,212 件",10.2657,8.3415,17.9976,16.5127),
                      ("Pair2 · 2,072 件",1.1070,.9320,2.4108,1.9764),
                      ("Missing1 · 缺失时间戳",1.7078,1.6082,6.941,8.7083),
                      ("Missing2 · 缺失时间戳",1.6671,1.5670,4.8778,6.6044)):
    for key,old,new in (("均值",a,b),("P99",x,y)):
        add("0.5.12","网络",label,"位置实验 · 网络更新"+key,"ms",old,new,
            [report("RA-0.5.12"),"bench-data/ra-0512/"+label.split()[0]+"-pairs.csv"],"同局交替 · 试验分支")
for scene,v,note in (("dev5 丢段 · 58,125 条",34.609,"丢弃 79–96"),("dev5 并发 A · 62,604 条",41.187,"丢弃 97–120"),
                     ("dev5 并发 B · 62,693 条",29.484,"无丢段"),("dev5 边界 · 65,063 条",41.750,"丢弃 79–96"),
                     ("RC1 · 36,640 条",15.282,"丢弃 79–96")):
    add("0.5.12","历史",scene,"到达实时阶段","秒",None,v,report("long-history"),note+" · 冻结量不同")
for kind,name,unit,a,b in (("网络","网络更新均值","ms",2.111,.825),("网络","网络 P99 窗均","ms",13.024,3.792),
                           ("内存","分配速率","MiB/s",8.66,8.63)):
    add("0.5.13",kind,"8 端 · 额外 4,500 件",name,unit,a,b,report("RA-0.5.13"),"0.5.12 RC1 → dev3 · 独立开服")
add("0.5.13","历史","约 3.7 万条历史","加入追赶","秒",14.156,13.406,report("RA-0.5.13"),"dev1 · 冻结 36,634 / 36,637 条")

def load_runs(num):
    fn=runpy.run_path(str(root/f"tools/bench/check_05{num}.py"))["run"]
    with redirect_stdout(io.StringIO()):
        return {p.name[:-11]:fn(p.name[:-11]) for p in sorted((bench/f"ra-05{num}").glob("*-period.txt"))}


def paired(num,tag,summary,label):
    topic=["四项合计","接收者索引","同艇分组","位置合计","模板","容量预判","写包合计","新位置下写包","新写包下位置"]
    if num==15:
        topic[1:3]=["到期调度","距离分档"]
        topic[4:6]=["共享事件","区间合包"]
    for pair,name in zip(("AF","AB","BC","AC","AD","DE","AE","CF","EF"),topic):
        a,b=pair
        src=f"bench-data/ra-05{num}/{tag}-pairs.csv"
        detail="每组 100 次 · 50 个镜像区块"
        if num==15:
            s=summary["changes"][pair]
            detail=f"均值降幅区间 {s['low']:+.1f}% 至 {s['high']:+.1f}% · 快于对照 {s['wins']}/50 块"
        for key,kind in (("med","中位"),("mean","均值")):
            def val(mode):
                if num==14:
                    return summary["medians" if key=="med" else "means"][mode]
                return summary["values"][mode][key]
            add(f"0.5.{num}","网络",label,f"{a}→{b} {name} · {kind}","ms",val(a),val(b),src,detail)


def independent(num,runs,x,y,scene):
    if x not in runs or y not in runs:
        return
    orig,dev=runs[x],runs[y]
    sources=[f"bench-data/ra-05{num}/{tag}.csv" for tag in (x,y)]
    for field,new,kind,title,unit in (
        ("net","avg_net_ms","网络","网络更新均值","ms"),
        ("p99","p99_net_ms","网络","网络 P99 窗均","ms"),
        ("update","avg_update_ms","模拟","模拟步均值","ms"),
        ("rate","updates_per_s","模拟","实际更新频率","次/s"),
        ("alloc","alloc_mb_per_s","内存","分配速率","MB/s"),
        ("sim","sim_per_wall","模拟","模拟时间 / 墙钟","倍")):
        key=field if num==14 else new
        add(f"0.5.{num}",kind,scene,title,unit,orig[key],dev[key],sources,
            f"独立开服 · {x} → {y} · 主机波动",field in ("rate","sim"))
    if num==15:
        for key,name in (("ri_stamps","原全表时间戳读取"),("ri_visits","精确候选访问")):
            add("0.5.15","计数",scene,name,"次",orig[key],dev[key],sources,
                "完整计时窗总数，受运行速率影响。原扫描为零仍有建表、边界与最终复核。")
        if x.startswith("Repeat"):
            return
        for key,name in (("pw_boot","建表读取"),("pw_partial","分界候选位数"),("es_hits","共享事件复用"),("es_direct","直接写入块")):
            add("0.5.15","计数",scene,name,"次",None,dev[key],sources[1],"开发版独有计数 · 不代表节省的毫秒数")


r14=load_runs(14)
for tag in ("Toggle16","Toggle32","Burst32"):
    paired(14,tag,r14[tag],tag[-2:]+" 端 · "+("混合" if "Toggle" in tag else "射弹")+" · 同局")
for n in ("16","32"):
    for prefix,desc in (("Base","首测"),("Ref","复测")):
        independent(14,r14,prefix+"Mix"+n,"DevMix"+n,n+" 端 · 旧包"+desc+" → dev2")
r15=load_runs(15)
for tag,d in sorted(r15.items(),key=lambda pair: (0 if pair[0].startswith("Final") else 1 if pair[0].startswith("Switch15Fire") else 2 if pair[0].startswith("Switch") else 3, pair[0]),reverse=False):
    if tag.startswith(("Final","Switch")):
        label=tag[-2:]+" 端 · "+("射弹" if "Fire" in tag else "混合")+" · "+("dev4" if tag.startswith("Switch15Mix") else "dev5")
        paired(15,tag,d,label)
    elif tag.startswith("Verify"):
        for key,name in (("ri_checked","排除判断核对"),("es_checked","事件编码核对"),("pw_limit","达到调度上限")):
            add("0.5.15","验证","dev"+str("ABCDE".index(tag[-1])+1)+" · 双算",name,"次",None,d[key],
                f"bench-data/ra-0515/{tag}.csv","启动或挂载失败时，计数为零不能证明通过")
for n in ("16","32"):
    independent(15,r15,"Old15Mix"+n,"Dev15Mix"+n,n+" 端 · 混合 · 旧包首测 → dev5")
    independent(15,r15,"Repeat15Mix"+n,"Dev15Mix"+n,n+" 端 · 混合 · 旧包复测 → dev5")
    independent(15,r15,"Old15Mix"+n,"New15Mix"+n,n+" 端 · 混合 · 早期 dev4")
for tag,name in (("Loose32","散落物"),("Fire32","射弹")):
    independent(15,r15,"Old15"+tag,"New15"+tag,"32 端 · "+name+" · 旧包首测 → dev5")

if (bench/"ra-0515/dev5/wire.csv").is_file():
    with redirect_stdout(io.StringIO()):
        timings=runpy.run_path(str(root/"tools/bench/check_0515.py"))["wire"]()
    for (peers,num),t in timings.items():
        for a,b,label in (("A","C","两项合计"),("A","B","仅共享"),("B","C","增加区间")):
            for k,metric,unit in (("med","中位","µs"),("mean","均值","µs"),("alloc","线程分配中位","B")):
                note="原生序列化器 · 全员相同的移除列表 · 每批摊销 · 无网络投递"
                if a+b=="AC":note+=f" · {t['wins']}/50 块更快"
                add("0.5.15","写包微测",f"{peers} 端 · {num} 条待移除 · 实发 {t['sent']}",label+" · "+metric,unit,
                    t[a][k],t[b][k],"bench-data/ra-0515/dev5/wire.csv",note)

target=Path(sys.argv[1]) if len(sys.argv)>1 else docs/"benchmark-archive"
target.mkdir(parents=True,exist_ok=True)
data=dict(groups=groups,rows=cases,files=library)
def table(file,cols,items):
    with (target/file).open("w",encoding="utf-8-sig",newline="") as f:
        w=csv.writer(f,lineterminator="\n")
        w.writerow(cols.split("|"))
        w.writerows(items)

table("manifest.csv","version|bytes|sha256|path",([x[k] for k in ("v","size","sha","path")] for x in library))
table("comparisons.csv","版本|领域|场景|指标|单位|基准|实测|改善百分比|期望方向|备注|证据",
      ([r["v"],r["kind"],r["scene"],r["metric"],r["unit"],r["a"],r["b"],
        None if r["pct"] is None else round(r["pct"],5),"高" if r["up"] else "低",r["note"]," | ".join(r["src"])] for r in cases))
t=(root/"tools/bench/atlas.html").read_text(encoding="utf-8")
assert t.count("__PAYLOAD__")==1
doc=t.replace("__PAYLOAD__",json.dumps(data,ensure_ascii=False,separators=(",",":"),allow_nan=False).replace("<",r"\u003c"))
(target/"index.html").write_bytes(doc.encode("utf8"))
print(len(library),"files,",sum(f["path"].endswith(".csv") for f in library),"CSV,",
      len(cases),"metrics,",sum(r["pct"] is not None for r in cases),"with baseline")
