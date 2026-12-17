"""Render the anonymised 17-round 0.5.10 dataset as a self-contained Chinese report."""
import csv
from html import escape
from pathlib import Path
import sys

folder = Path(__file__).resolve().parents[2] / "docs/bench-data/server-session-0510"
with (folder / "rounds.csv").open(encoding="utf-8-sig") as f:
    data = [r for r in csv.DictReader(f) if r["phase"] == "play" and r["round"] != "all"]
with (folder / "play-peaks.csv").open(encoding="utf-8-sig") as f:
    peaks = list(csv.DictReader(f))
if len(data) != 17 or sum(int(r["steps"]) for r in data) != 529756 or len(peaks) != 39:
    raise ValueError("This annotated report is specific to the December 16 session.")

html = """<!doctype html><html lang="zh-CN"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1"><title>RA 专服长局 · 17 轮复盘</title>
<style>
*{box-sizing:border-box}body{background:#f1f5f7;color:#132c3a;font:16px/1.65 'Microsoft YaHei',sans-serif;margin:0}
main{max-width:1080px;margin:0 auto;padding:3vw 3vw 50px}header{background:#0d3446;color:white;border-radius:18px;padding:28px}
h1{font-size:clamp(26px,4vw,39px);line-height:1.25;margin:12px 0}h2{font-size:21px;margin:28px 0 10px}
header small{color:#85e4d1;letter-spacing:1px}header p{color:#c9dfe9;margin-bottom:0}
section{display:grid;grid-template-columns:repeat(auto-fit,minmax(185px,1fr));gap:10px;margin:14px 0}
article,details,.box{padding:16px;background:white;border:1px solid #d5e3e8;border-radius:12px}
article b{font-size:29px;display:block;color:#08695f}article span,small{color:#4e6570;font-size:14px}
nav{display:flex;flex-wrap:wrap;gap:14px}a{color:#00635c;text-underline-offset:3px}summary{cursor:pointer;font-weight:bold}
.box{overflow:auto}table{width:100%;border-collapse:collapse;min-width:695px;font-size:14px;font-variant-numeric:tabular-nums}
td,th{padding:7px;text-align:right;white-space:nowrap}th{background:#e5eff1}tr{border-bottom:1px solid #e8edef}
.mark{background:#fff4dd}.good{background:#e2f6ef}td.bar{min-width:142px;text-align:left}
i{display:inline-block;background:#247c86;height:10px;border-radius:3px;margin-right:6px}
details{margin:10px 0}strong{color:#9a5017}.hint{color:#4e6570;font-size:14px}tr:target{outline:2px solid #bd7e2e}
@media print{main{padding:0}details,article{break-inside:avoid}header{background:white;color:#132c3a}header p,header small{color:inherit}}
</style><main><header><small>RUNTIME ACCELERATOR　/　2026.12.16　/　专用服务器</small>
<h1>大部分时间能跟上，卡顿集中在少数窗口</h1><p>0.5.10 RC1 · 游戏 1.15.38.1 · LuaCs 1.0.124 · 17 轮 · 899 个窗口。下方游玩统计剔除启动窗和 16 个换图窗。</p></header>
<section><article><b>529,756</b><span>正常游玩模拟步</span></article><article><b>23</b><span>超过 50 毫秒的模拟步</span></article>
<article><b>2 / 882</b><span>模拟速率低于 0.99 的游玩窗</span></article><article><b>1.89 ms</b><span>各窗平均模拟步耗时的中位数</span></article></section>
<nav><a href="#r10">第 10 轮 · 地图实体</a><a href="#r13">第 13 轮 · 已占领站</a><a href="#r14">第 14 轮 · 离站航线</a><a href="#peak">查看 39 个异常窗口</a></nav>
<h2>逐轮读数</h2><div class="box"><table><thead><tr><th>轮</th><th>场景</th><th>窗数</th><th>平均步时</th><th>窗 P99</th>
<th>峰值步时</th><th>超 50 ms 步数</th><th>网络耗时 ms/s</th></tr></thead><tbody>"""
for r in data:
    num = int(r["round"])
    station = r["level"] == "Outpost"
    label = ("已占领站" if r["start_owned"] == "True" else "哨站") if station else "航线"
    cls = "mark" if num in (7,10,14) else "good" if num == 13 else ""
    net = float(r["net_ms_per_s_median"])
    values = (num, label, int(r["windows"]), *(f"{float(r[k]):.2f}" for k in (
        "avg_update_ms_median", "p99_update_ms_median", "peak_max_update_ms")), int(r["over50"]))
    html += f'<tr id="r{num}" class="{cls}">'+"".join(f"<td>{x}</td>" for x in values)
    html += f'<td class="bar"><i style="width:{net:.2f}px"></i>{net:.1f}</td></tr>'
html += """</tbody></table><p class="hint">步时单位为毫秒，平均步时、窗 P99 和网络耗时均取该轮各窗中位数。网络耗时为每秒 GameServer.Update 用时，与玩家延迟不同。各轮时长不同，尖峰次数要结合窗数看。</p></div>
<h2>四个需要分开检查的问题</h2>
<details open><summary>已占领哨站和跨图等待</summary>第 13 轮约 7 分钟，25,224 步中有 3 步超过 16.67 ms，未见持续失速。跨图窗最大步外空隙 31.53 秒，DLC 加载约 0.79 秒，不能解释全部等待。第 14 轮已在航线。这里没有客户端帧时间。</details>
<details open><summary>地图实体与物理尖峰</summary>第 10 轮未占领哨站的相邻两窗共出现 10 个超过 50 ms 的步，最慢步内地图实体入口约 38–39 ms。第 7 轮最慢一步 265.63 ms，物理 World.Step 占 253.63 ms。需要分别追踪分配与物理负载。</details>
<details open><summary>网络尖峰及重复计算</summary>第 453、536 窗最大网络调用分别约 215、204 ms，同窗 GC 总暂停仅约 46、16 ms。待发索引全程查询 1,177,620 次，检查 102,171,721 个候选。单凭次数不能认定尖峰来自索引。</details>
<details open><summary>编号边界与新版本</summary>本次历史事件高水位为 16,272，未记录半区风险。新专服实验在人工延迟和高事件负载下复现了另一种停滞。旧服位置捷径命中率仅 2.68%，无法套用静止物品压力测试的收益。</details>
<h2 id="peak">39 个异常窗口</h2><p class="hint">按原始 metrics 数据行编号。筛选条件为网络或模拟峰值超过 50 ms、步 P99 超过 16.667 ms、步外间隙超过 100 ms，满足任意一项即保留。物理和地图列仅对应最慢模拟步。GC 是整窗累计。</p>
<div class="box"><table><thead><tr>"""+"".join(f"<th>{k}</th>" for k in (
    "窗口","轮","峰值步时","物理","地图","网络峰值","最大步外间隙","GC","超 50 ms 步数"))+"</tr></thead><tbody>"
for r in peaks:
    cols = [int(r["ordinal"]), int(r["round"])]
    cols += [f"{float(r[k]):.2f}" for k in ("max_update_ms","world_worst_ms","map_worst_ms","max_net_ms","gap_ms","gc_pause_ms")]
    cols += [int(r["over50"])]
    html += "<tr>"+"".join(f"<td>{escape(str(v))}</td>" for v in cols)+"</tr>"
html += "</tbody></table></div><p>来源为匿名分轮汇总与异常窗口明细。没有同场景开关对照，不能计算整服提速。</p></main></html>"
Path(sys.argv[1]).write_bytes(html.encode("utf-8"))
