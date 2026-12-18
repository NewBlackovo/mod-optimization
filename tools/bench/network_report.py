"""Create a self-contained Chinese HTML report, using only the checked measurements."""
from pathlib import Path
import runpy
import sys

run = runpy.run_path(str(Path(__file__).with_name("check_0514.py")))["run"]
labels = ["旧版批处理", "接收者索引", "索引 + 同艇分组", "事件模板", "模板 + 容量预判", "四项全开"]


def panel(n):
    trials = [run(k+str(n)) for k in ("BaseMix", "RefMix", "DevMix")]
    new = trials[-1]
    test = run("Toggle"+str(n))
    mean = test["means"]
    cmp = test["comparisons"]
    saving, low, high, wins = cmp["AF"]
    med = test["medians"]
    mid, least, most, _ = test["robust"]["AF"]
    bars = ""
    for k,label in zip("ABCDEF",labels):
        bars += f"""<div class="bar {'accent' if k=='F' else ''}">
        <span>{k}　{label}</span><div class="track"><div style="width:{100*med[k]/max(med.values()):.2f}%"></div></div>
        <b>{med[k]:.2f}</b></div>"""
    compare = ""
    for key,name in [("AC","位置两项"),("AE","写包两项"),("AB","接收者索引"),("BC","增加距离筛选"),
                     ("AD","事件模板"),("DE","增加容量预判"),("AF","四项合计")]:
        delta,lo,hi,w = cmp[key]
        compare += f"""<tr><td>{name}</td><td>{key[0]} → {key[1]}</td>
        <td>{test["robust"][key][0]:+.1f}%</td><td class="{'good' if lo>0 else 'dim'}">{delta:+.1f}%</td><td>{lo:+.1f} 至 {hi:+.1f}%</td><td>{w}/50</td></tr>"""
    separate = ""
    counters = ""
    for label,t in zip(("0.5.13 首轮","0.5.13 复测","0.5.14 dev2"),trials):
        separate += f"""<tr><td>{label}</td><td>{t["items"]:,.0f}</td><td>{t["net"]:.3f}</td><td>{t["p99"]:.2f}</td>
        <td>{t["update"]:.2f}</td><td>{t["rate"]:.2f}</td><td>{t["alloc"]:.2f}</td></tr>"""
        for r in t["windows"]:
            counters += f"""<tr><td>{label}</td><td>{r["utc"][11:19]}</td><td>{r["avg_net_ms"]}</td>
            <td>{r["p99_net_ms"]}</td><td>{r["avg_update_ms"]}</td><td>{r["updates_per_s"]}</td></tr>"""
    def total(k):
        return sum(int(r[k]) for r in new["windows"])
    return f"""
    <section class="size{n}">
      <header>
        <div><small>同局交替 · {n} 个协议客户端</small>
        <h2>{mid:.1f}% <em>执行物品同步时的中位耗时降幅</em></h2>
        <strong>{med["A"]:.2f} → {med["F"]:.2f} ms</strong>　<span>每组 100 次</span></div>
        <div class="summary"><div>逐区块剔除后的均值降幅　<b>{least:.1f}% ~ {most:.1f}%</b></div>
        <div>更快的区块　<b>{wins} / 50</b></div><div>平均耗时　<b>{mean["A"]:.2f} → {mean["F"]:.2f} ms</b></div></div>
      </header>
      <article><h3>同一局内，哪一项省时最多？</h3>
        <p>专服 GameServer.Update 在实际执行物品同步时的中位耗时，单位为毫秒。条形越短越快。A 在新版程序内关闭四项，保留旧版批处理。</p>
        <div class="chart">{bars}</div>
        <div class="overflow"><table><thead><tr><th>功能</th><th>对比</th><th>中位数降幅</th><th>均值降幅</th><th>均值降幅 95% 区间</th><th>更快区块</th></tr></thead>
        <tbody>{compare}</tbody></table></div>
        {('<p class="notice">旧路径有一次 770.97 ms 尖峰。所有样本均保留。剔除含该值的整个区块后，四项合计仍节省约 54.2%。</p>' if n==32 else '')}
        <p>正值代表省时。区间跨零时，该项的独立贡献仍不确定。各项有交互，百分比不能相加。</p>
      </article>
      <article><h3>两份原包分别开局</h3>
        <p>下表统计所有网络更新，包含没有发物品包的帧。与上图计时范围不同。每局加载 4,500 件散落物，设置每秒发射 155 枚射弹，上限 400。</p>
        <div class="overflow"><table><thead><tr><th>构建</th><th>物品数</th><th>网络 ms</th><th>窗口 P99</th><th>模拟 ms</th><th>每秒更新</th><th>分配 MiB/s</th></tr></thead>
        <tbody>{separate}</tbody></table></div>
        <p class="notice">两轮对照的模拟耗时存在明显差异。请结合每秒更新数阅读。窗口 P99 是各个完整窗口 P99 的均值。计时均使用默认频率与队列规则。</p>
        <details><summary>展开全部稳定期窗口</summary><div class="overflow"><table><thead><tr><th>构建</th><th>UTC</th><th>网络 ms</th><th>P99 ms</th><th>模拟 ms</th><th>每秒更新</th></tr></thead>
        <tbody>{counters}</tbody></table></div></details>
      </article>
      <article><h3>0.5.14 的实际工作量</h3>
        <p>按人逐项复查的次数为 {total("ri_visits"):,}，筛选前共 {total("ri_possible"):,} 个接收者与物品组合。仍读取了 {total("ri_stamps"):,} 条时间戳。长队列预先排除了 {total("ri_pending"):,} 次重复候选。</p>
        <p>生成事件复用了 {total("lw_shared"):,} 次载荷，容量预判提前识别 {total("lw_overflow"):,} 次当前包放不下的事件。队列保留后续发送机会。</p>
      </article>
    </section>"""

head = """<!doctype html><html lang="zh-CN"><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Runtime Accelerator 0.5.14 · 多人网络实测</title>
<style>
:root{--ink:#112938;--deep:#073746;--sea:#00786c;--dim:#506674;--edge:#dce5e9}
body{margin:0;color:var(--ink);font:16px/1.7 system-ui,'Microsoft YaHei',sans-serif;background:#edf2f4;font-variant-numeric:tabular-nums}
main{max-width:880px;margin:0 auto;padding:38px 20px}
small{font-weight:700;letter-spacing:1.5px}
h1,h2,h3{line-height:1.25;margin:10px 0}
h1{font-size:clamp(27px,4vw,40px)}
h2{font-size:clamp(46px,8vw,62px);color:#7aecd3;letter-spacing:-1px}
h3{font-size:21px}em{display:block;font-style:normal;font-size:16px;letter-spacing:.5px;color:#fff}
p{margin:10px 0;color:var(--dim);font-size:15px}
label{display:inline-block;padding:8px 26px;cursor:pointer;border:1px solid #b8cbd2;background:white;border-radius:30px;margin:8px 6px 18px 0}
input{position:absolute;opacity:0}
input:checked+label{background:var(--deep);border-color:var(--deep);color:white}
input:focus-visible+label{outline:3px solid #12b5a3}
header{border-radius:18px;background:var(--deep);color:white;padding:28px 32px;display:flex;justify-content:space-between;gap:20px;flex-wrap:wrap;align-items:center}
header small,header span{color:#c0d7db}.summary>div{display:flex;gap:20px;justify-content:space-between;padding:7px;border-bottom:1px solid #ffffff36}
article{background:white;border-radius:18px;padding:20px 30px;margin:16px 0}
.chart{margin:24px 0}.bar{display:grid;grid-template-columns:170px auto 56px;gap:14px;align-items:center;font-size:15px;padding:5px 0}
.track{background:#eef3f5;border-radius:3px}.track div{height:18px;background:#8da8b5;border-radius:3px}
.accent .track div{background:var(--sea)}.accent,.good{color:var(--sea);font-weight:700}.dim{color:var(--dim)}
.bar b{text-align:right}table{border-collapse:collapse;width:100%;font-size:14px;white-space:nowrap}
td,th{text-align:right;padding:10px 8px;border-bottom:1px solid var(--edge)}
td:first-child,th:first-child{text-align:left}th{background:#edf3f5}tr:last-child{font-weight:bold}
.overflow{overflow-x:auto}.notice{background:#fff6e5;color:#6e4b0b;padding:12px 16px;border-radius:10px}
summary{cursor:pointer;color:var(--sea);font-weight:bold;margin:16px 0}
@media screen{#s16:checked~.size32,#s32:checked~.size16{display:none}}
@media(max-width:620px){main{padding:20px 12px}header,article{padding:16px}.bar{font-size:12px;grid-template-columns:128px auto 42px;gap:6px}}
@media print{section{break-before:page}input,label{display:none}article,header{break-inside:avoid}header,header small,h2,em{color:black}*{print-color-adjust:exact}}
</style>
<main>
<small>RUNTIME ACCELERATOR　/　0.5.14 DEV2　/　2026.12.18</small>
<h1>多人同步与实时事件实测</h1>
<p>Windows 专服　·　潜渊症 1.15.40.0　·　LuaCs 1.0.125　·　回环协议客户端</p>
<input type="radio" name="size" id="s16"><label for="s16">16 人</label>
<input type="radio" name="size" id="s32" checked><label for="s32">32 人</label>
"""
tail = """
<article><h3>怎样复核这些结果</h3>
<p>每局预热后，在同一进程内进行 50 个区块的交替实验。每区块先随机排列六种模式，再倒序重复一次。以完整区块为单位重采样 5,000 次，区间仅反映该局的区块波动。独立开局按 77 秒计时段去掉开头 10 秒后取全部完整窗口。</p>
<p>另一次 32 人校验复核 53,553,737 次被排除的位置判断与 391,749 次事件编码，记录到的差异为零。离线验证涵盖 68 组容量、写包字节与已发送列表检查。</p>
<p>两版均有 32 人玩家列表超过 1,170 字节的原生警告。机器人的收包不能替代真人客户端、跨网延迟或长期战役验证。网络耗时降幅不能直接换算成玩家帧率。</p>
<p>构建 v11540-dev-0514-2　·　源码 881f70c　·　复算 tools/bench/check_0514.py</p>
</article>
</main></html>"""

if __name__ == "__main__":
    burst = run("Burst32")
    am, bm = burst["medians"]["A"], burst["medians"]["E"]
    s, lo, hi, wins = burst["comparisons"]["AE"]
    extra = f"""<article><h3>单独考察 32 人实时写包</h3>
    <p>仅设置每模拟秒发射 220 枚射弹，移除额外的 4,500 件散落物负载。位置路径固定为旧批处理。打开模板和预判后，A → E 的中位耗时由 {am:.2f} 变为 {bm:.2f} 毫秒，中位数降幅为 {100*(1-bm/am):+.1f}%。</p>
    <p>均值降幅 {s:+.1f}%，区块重采样区间 {lo:+.1f}% 至 {hi:+.1f}%，50 个区块中有 {wins} 个更快。只增加容量预判时，均值降幅为 {burst["comparisons"]["DE"][0]:+.1f}%。</p></article>"""
    Path(sys.argv[1]).write_text(head+panel(16)+panel(32)+extra+tail, encoding="utf-8")
