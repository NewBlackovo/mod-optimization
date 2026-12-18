"""Generate the offline RC1 report from checked-in, anonymized measurements."""
import csv
import json
from pathlib import Path
import runpy
import sys

here = Path(__file__).resolve().parent
check = runpy.run_path(str(here/"long_history_check.py"), run_name="__main__")
lines, values = check["lines"], check["values"]
data = check["root"].parent
trials = []
for tag, index, label in [
        ("LongBase2",0,"dev4 对照"), ("Long35",0,"首次修复"), ("Long58Drop",0,"单端丢段"),
        ("LongPair",0,"并发 A · 丢段"), ("LongPair",1,"并发 B"), ("LongEdge",0,"追赶中越界"),
        ("LongRC",0,"RC1 · 丢段")]:
    client=lines(f"{tag}-visit{index}.txt")
    history=[values(s) for s in client if s.startswith("[history]")]
    state=[values(s) for s in lines(tag+"-network.txt") if s.startswith("t=") and f"slot={3+index} " in s]
    end=int(state[-1]["frozen"])
    sample=[values(s) for s in client if s.startswith("[fake] t=")]
    elapsed=next((int(x["elapsedMs"]) for x in history if "received" in x),None)
    lost=next((x["count"] for x in history if "dropSegment" in x),"0")
    measured=f"{elapsed/1000:.3f} 秒" if elapsed else ("20 秒内*" if history else "40 秒仍未进入")
    trials.append(f'<tr><th>{label}</th><td>{end:,}</td><td>{lost}</td><td>{measured}</td><td>{int(state[-1]["ack"]):,}</td><td>{sample[-1]["t"]}</td></tr>')
with (data/"round-spikes-10-14/windows.csv").open(encoding="utf-8-sig") as f:
    records = [[float(r[k]) for k in ("round","ordinal","over16","over50","max_update_ms","map_worst_ms",
                "world_worst_ms","map_alloc_mib","max_net_ms","items_delta","p99_update_ms")]
               for r in csv.DictReader(f) if r["phase"] not in ("load","first") and
               (int(r["ordinal"]) in range(469,554) or int(r["ordinal"]) in range(608,742))]
if len(records)!=219: raise ValueError("window selection")
html="""<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Runtime Accelerator · 0.5.12 RC1 验证报告</title>
<style>
*{box-sizing:border-box}body{background:#ecf1f2;color:#173443;font:16px/1.75 system-ui,'Microsoft YaHei',sans-serif;margin:0}
main{max-width:1080px;margin:auto;padding:24px 3vw 60px}header,section{border-radius:16px;padding:clamp(16px,3vw,32px);background:white;margin-bottom:16px}
header{background:#102e3a;color:#fff}header p{color:#c8e4e5}header small{color:#8edfd2}small,figcaption{font-size:14px;color:#4d6470}
h1,h2,h3{line-height:1.4;margin:6px 0 14px}h1{font-size:clamp(25px,4vw,39px)}h2{font-size:22px}h3{font-size:18px;margin-top:19px}
p{margin:10px 0}table{border-collapse:collapse;width:100%;min-width:585px;text-align:right;font-variant-numeric:tabular-nums}
td,th{padding:9px 7px;border-bottom:1px solid #dee7eb;white-space:nowrap}th:first-child{text-align:left}thead{background:#edf4f5;font-size:14px}tbody tr:last-child{background:#dcf5ee;color:#064f46}
.scroller{overflow:auto}button{padding:7px 13px;border:1px solid #b5cad0;border-radius:8px;background:#fff;color:#134556;cursor:pointer;font:inherit;margin:2px}
button[aria-pressed=true]{color:white;background:#116b62}input{width:100%;accent-color:#116b62;cursor:pointer}strong,b{color:#00675d}code{overflow-wrap:anywhere;color:#0f4854;background:#edf4f5;padding:2px 4px}
.note{padding:12px 16px;border-left:4px solid #c26a20;background:#fff5e8}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:9px}
.grid div{padding:10px;background:#f2f6f7;border-radius:8px}.grid b{display:block;font-size:21px}svg{width:100%;display:block}#plot{background:#f6f9fa;margin-top:10px;border-radius:10px}
@media print{main{padding:0}body{background:white;font-size:11pt}header{color:#152f3b;background:white}header p,header small{color:#152f3b}section{break-inside:avoid;padding:12px 0}button,input{display:none}table{font-size:10pt}}
</style><main>
<header><small>RUNTIME ACCELERATOR　/　0.5.12 RC1　/　2026-12-17</small>
<h1>长历史中途加入恢复同步</h1><p>在 Windows 1.15.40.0 专服和 LuaCs 1.0.125 下，旧版卡在第 0 条的场景已经通过修复验证。还验证了丢段重试、两端并发、实时编号回绕，以及冻结后总数继续增长的情况。</p></header>
<section><h2>01　实际专服回环结果</h2>
<div class="scroller"><table><thead><tr><th>场景</th><th>冻结历史</th><th>丢弃条数</th><th>进入实时</th><th>末次实时 ACK¹</th><th>末次采样</th></tr></thead><tbody>@@rows@@</tbody></table></div>
<small>¹ 对照组停在历史阶段，显示历史 ACK。其他组展示服务端实时序号，16 位跨零后数值会变小。末次采样按观察端进程启动计时。* 早期组只有 10 秒间隔采样，精确耗时从首个历史段算到首个实时段。</small>
<p>3 个常驻协议端持续接收，另加 1–2 个观察端。丢段由测试端故意忽略一整个初始段完成。并发 A、B 的实时起点为 64,700 和 64,847，之后确认推进到 1,509 和 1,858。用真实客户端 DLL 重放并发、越界、RC1 四路共 6,930 个段记录，以空事件替代实体载荷，每段进度均一致。</p>
<p>交付包只额外开启详细日志。忽略第 79–96 条之后，15.219 秒收齐，15.282 秒首次接收实时段，第 50 秒仍在线。三名常驻端在测试结束前均在线，执行 end 和 exit 后记录到 ServerShutdown 以及 Steam 管道告警，已保留原文。</p><p class="note">本次覆盖的是特定同步卡死。真人图形端、实际战役存档和复杂混装尚未完成验收。若玩家加入前历史已经超过 65,535，原协议的计数已截断，本包不能恢复丢失的高位。</p></section>
<section><h2>02　为何会卡在 0</h2>
<p>服务端按 16 位编号判断新旧，历史超过半区时可能从列表尾部就判定没有待发事件。即使从头开始发送，对 58,125 条冻结历史，原版部分确认校验最早接受的正数是 <strong>25,357</strong>。在此之前反复发送前几包会妨碍客户端追赶。</p>
<p>修复按每个连接的实际写包时间戳轮转发送起点。未收到可接受的确认时会回到开头重试。有确认后恢复正常游标。客户端仍按连续编号接收。服务端继续执行原版校验、重发间隔、超时与清理，没有人为确认或跳过模拟。</p>
<p>临界测试冻结 65,063 条，追赶时服务端总数超过 65,535。修复在入局时检查整个冻结前缀，再核对列表和边界对象。验证这次同步仍能完成，记录到 1,188 次越界后的选择。</p></section>
<section><h2>03　大服第 10、14 轮逐窗查看</h2>
<p>旧服为 0.5.10 RC1，历史索引高水位只有 16,272。第 10 轮为哨站，第 14 轮为航线。去掉换图与首窗，共 219 个游玩窗口。每窗约 10 秒。</p>
<nav id="nav"></nav><div id="plot"></div>
<label for="cursor">拖动选窗，或使用方向键。深青柱为整窗地图分配，橙线为最慢模拟步，竖线为选中窗口。</label>
<input id="cursor" type="range" step="1" min="0" value="0">
<h3 id="heading"></h3><div class="grid" id="readout" aria-live="polite"></div>
<h3>第 10 轮的两次密集活动</h3>
<p>484–488 窗中，3,003 步有 66 步超过 16.67 毫秒，10 步超过 50 毫秒。中间的 486 窗分配回落至 1.08 MiB，487 窗又达到 593.31 MiB。536 窗网络更新另有 203.85 毫秒的峰值，同窗模拟最慢仅 5.45 毫秒。</p>
<h3>第 14 轮的混合负载</h3>
<p>705–710 窗中，3,603 步有 55 步超预算、4 步超过 50 毫秒，物品与物理体均净减 146。708 窗最慢一步用时 98.81 毫秒，地图占 71.69 毫秒。705 窗最慢一步用时 51.28 毫秒，地图只占 0.008 毫秒，主要耗时尚未归属。</p>
<p>事后筛出地图分配达到 32 MiB 的 26 窗，覆盖 157/167 个超预算步和 14/14 个超 50 毫秒步。若等下一窗才打开诊断，只能覆盖 6/14 个超 50 毫秒步。</p></section>
<section><h2>04　如何定位下一次慢步</h2>
<p>新诊断已在专服验证。一次合成压力测试中，1,271 次队列内物品构造共占 374.44 毫秒，队列处理 384.50 毫秒，整步 397.18 毫秒。另一窗地图分配约 166.49 MiB，却没有一步超预算。嵌套时间不可累加，这组实验只能说明集中创建是值得追查的机制。</p>
<p>短时采样可在专服根目录 ReboundGuardSettings.txt 分行写入 <code>DetailedProfiling=true</code>、<code>ProfileItemLifecycle=true</code> 并重启。ItemLifecycle 同窗保留最慢步、地图耗时及分配峰值、队列峰值和前 8 个超预算步。三项读数为调用数、毫秒、当前线程分配字节。完成后关闭再重启。</p></section>
<section><h2>05　部署与回退</h2>
<ol><li>停服备份。解压 RC1，将含 filelist.xml 的目录放入 LocalMods，按 LuaCs 要求允许 C#，只启用一份 RA。</li>
<li>核对 <code>v11540-rc-0512-1</code>。默认自动启用。若沿用旧配置，请检查 baseline、LabHistoryCursor 和 LabLongHistory 是否关闭了修复。</li>
<li>需核验时分行设置 <code>DetailedDiagnostics=true</code> 并重启。查看 NetworkIntegrity 中 cursor 和 longHistory 是否均为 True。按同一冻结边界检查 mid=False 和实时 ACK 继续推进。</li>
<li>单独回退可设 <code>LabLongHistory=false</code> 并重启。完整回退请停服并恢复原包和配置备份。</li></ol>
<small>仅交付本地发布候选包。附带匿名数据、复算脚本与源码。没有向工坊发布，没有合并 main。</small></section></main>
<script>
const all=@@records@@, by=id=>document.getElementById(id), cursor=by('cursor');
let rows=[];
const keys=[484,486,487,488,536,705,707,708,710];
function render(){
 let i=Number(cursor.value), r=rows[i], width=880/rows.length, x=k=>50+(k+.5)*width;
 let line=rows.map((v,k)=>x(k)+','+(195-v[4]*1.7)).join(' ');
 by('plot').innerHTML='<svg viewBox="0 0 980 224" role="img" aria-label="每窗地图分配及最慢步"><g font-size="16" fill="#294957"><text x="10" y="21">600 MiB</text><text x="892" y="21">100 ms</text><text x="48" y="218">'+rows[0][1]+'</text><text x="903" y="218">'+rows[rows.length-1][1]+'</text></g>'+
 rows.map((v,k)=>'<rect x="'+(x(k)-width*.42)+'" y="'+(195-v[7]*170/600)+'" width="'+width*.84+'" height="'+v[7]*170/600+'" fill="#16796e"/>').join('')+
 '<polyline points="'+line+'" stroke="#be5317" fill="none" stroke-width="2.4"/><path stroke="#162f43" stroke-width="2" d="M'+x(i)+' 25v170"/></svg>';
 by('heading').textContent='第 '+r[0]+' 轮　·　第 '+r[1]+' 窗';
 by('readout').innerHTML=[['最慢模拟步',r[4].toFixed(2)+' ms'],['该步地图',r[5].toFixed(3)+' ms'],['该步物理',r[6].toFixed(3)+' ms'],['整窗地图分配',r[7].toFixed(2)+' MiB'],['超预算 / 超 50 ms',r[2]+' / '+r[3]+' 步'],['网络更新峰值',r[8].toFixed(2)+' ms'],['物品净变化',r[9]],['模拟 P99',r[10].toFixed(2)+' ms']].map(p=>'<div>'+p[0]+'<b>'+p[1]+'</b></div>').join('');
 for(const b of by('nav').children)b.setAttribute('aria-pressed',String(Number(b.textContent)===r[1]));
}
function choose(id){rows=all.filter(r=>r[0]===(id<600?10:14));cursor.max=rows.length-1;cursor.value=rows.findIndex(r=>r[1]===id);render()}
for(const id of keys){let b=document.createElement('button');b.textContent=id;b.onclick=()=>choose(id);by('nav').append(b)}
cursor.oninput=render;choose(487);
</script></html>"""
Path(sys.argv[1]).write_bytes(html.replace("@@rows@@","".join(trials)).replace("@@records@@",json.dumps(records)).encode())
