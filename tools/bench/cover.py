#!/usr/bin/env python3
"""Render the Workshop cover (1254x1254) from summarize.py JSON results.

Usage: python3 -I cover.py SUMMARY.json OUT.png [version] [scenario label]
Dark surface; baseline = categorical slot 2 (orange), optimized = slot 1 (blue), validated
with the dataviz palette checker for the dark surface. One small multiple per metric (each
with its own scale - never a dual axis); every bar is direct-labelled.
"""
import json
import sys

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib import font_manager

FONT = "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc"
font_manager.fontManager.addfont(FONT)
plt.rcParams["font.family"] = font_manager.FontProperties(fname=FONT).get_name()

SURFACE, TEXT, TEXT2, GRID = "#191919", "#efefef", "#9c9c9c", "#3a3a3a"
OPT, BASE = "#338ced", "#e76624"

data = json.load(open(sys.argv[1]))
out = sys.argv[2]
version = sys.argv[3] if len(sys.argv) > 3 else "0.4.2"
scenario = sys.argv[4] if len(sys.argv) > 4 else "空闲潜艇"
runs = f"基线 {data['baseline']['windows']} 窗口 / 优化 {data['optimized']['windows']} 窗口（每窗口 10 s）"


def change(data, metric):
    b, o = data["baseline"][metric], data["optimized"][metric]
    return (o - b) / b * 100 if b else 0.0


fig = plt.figure(figsize=(12.54, 12.54), dpi=100, facecolor=SURFACE)
fig.text(0.06, 0.945, "深潜稳帧 Rebound Guard", color=TEXT, fontsize=40, weight="bold")
fig.text(0.06, 0.905, f"v{version} · Barotrauma 1.15 · LuaCs 插件版 · 客户端 + 服务端", color=TEXT2, fontsize=17)
fig.text(0.06, 0.875, f"实测：原版专用服务端 1.15.33.2 + LuaCs 1.0.121 + T.S.M MISSIONS · 同种子 · {scenario}", color=TEXT2, fontsize=14)
fig.text(0.06, 0.852, runs, color=TEXT2, fontsize=13)

heroes = [
    (change(data, "alloc_mb_per_s"), "托管内存分配速率"),
    (change(data, "gc_pause_ms"), "GC 暂停时间"),
    (change(data, "max_update_ms"), "最大卡顿尖峰（平均）"),
]
for i, (value, label) in enumerate(heroes):
    x = 0.06 + i * 0.31
    fig.text(x, 0.775, f"{value:+.0f}%", color=OPT if value < 0 else BASE, fontsize=60, weight="bold")
    fig.text(x, 0.745, label, color=TEXT, fontsize=16)

metrics = [
    ("avg_update_ms", "平均每 tick 耗时 (ms)"),
    ("p99_update_ms", "P99 每 tick 耗时 (ms)"),
    ("max_update_ms", "最大单 tick 耗时 (ms)"),
    ("alloc_mb_per_s", "托管内存分配 (MB/s)"),
    ("gc_pause_ms", "GC 暂停 (ms / 10 s)"),
    ("gc_gen0", "GC 次数 (Gen0 / 10 s)"),
]
top, height, gap = 0.68, 0.088, 0.012
for row, (metric, title) in enumerate(metrics):
    y = top - row * (height + gap)
    for col, name in enumerate([""]):
        ax = fig.add_axes([0.06, y - height, 0.86, height - 0.026], facecolor=SURFACE)
        b, o = data["baseline"].get(metric, 0), data["optimized"].get(metric, 0)
        vmax = max(b, o) * 1.28 or 1
        ax.barh([1, 0], [b, o], color=[BASE, OPT], height=0.62, edgecolor=SURFACE, linewidth=2)
        for yy, v in ((1, b), (0, o)):
            ax.text(v + vmax * 0.015, yy, f"{v:.2f}", va="center", color=TEXT, fontsize=12)
        ax.set_xlim(0, vmax); ax.set_yticks([]); ax.set_xticks([])
        for spine in ax.spines.values(): spine.set_visible(False)
        ax.axvline(0, color=GRID, linewidth=1)
        pct = (o - b) / b * 100 if b else 0.0
        ax.set_title(f"{title}   {pct:+.0f}%", loc="left", color=TEXT, fontsize=13, pad=3)

# Legend (identity never colour-alone: bars are also direct-labelled and ordered base->opt).
fig.patches.extend([
    plt.Rectangle((0.06, 0.04), 0.018, 0.018, color=BASE, transform=fig.transFigure, figure=fig),
    plt.Rectangle((0.25, 0.04), 0.018, 0.018, color=OPT, transform=fig.transFigure, figure=fig),
])
fig.text(0.083, 0.042, "原版（全部优化关闭）", color=TEXT, fontsize=14)
fig.text(0.273, 0.042, "深潜稳帧（全部优化开启）", color=TEXT, fontsize=14)
fig.text(0.06, 0.012, "行为等价：零订阅事件跳过、零分配读锁、标签索引、O(1) 活动刚体表、碰撞体双更新修复 · 越短越好 · P99 仅 1 局优化样本，差异不显著",
         color=TEXT2, fontsize=11)
fig.savefig(out, facecolor=SURFACE)
print("wrote", out)
