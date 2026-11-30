#!/usr/bin/env python3
"""Eye-catching Workshop cover (1254x1254) from measured bench data.

Usage: python3 -I cover2.py BENCH_DATA_DIR OUT.png [version]
BENCH_DATA_DIR holds summary.json and run*_{baseline,optimized}.csv from tools/bench.
All numbers are measured; the GC-stall strip uses the per-window gc_pause_ms of the runs
(round-start window excluded), so it shows how often the server froze for >= 250 ms.
"""
import csv
import glob
import json
import math
import os
import random
import sys

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib import font_manager
from matplotlib.patches import Circle, FancyBboxPatch
from matplotlib import patheffects as pe

FONT = "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc"
font_manager.fontManager.addfont(FONT)
plt.rcParams["font.family"] = font_manager.FontProperties(fname=FONT).get_name()

data_dir, out = sys.argv[1], sys.argv[2]
version = sys.argv[3] if len(sys.argv) > 3 else "0.4.3"
summary = json.load(open(os.path.join(data_dir, "summary.json")))
base, opt = summary["baseline"], summary["optimized"]
pct = lambda m: (opt[m] - base[m]) / base[m] * 100


def stalls(profile):
    counts = []
    for path in sorted(glob.glob(os.path.join(data_dir, f"run*_{profile}.csv"))):
        rows = list(csv.DictReader(open(path)))[1:]  # skip round-start window
        counts.append(sum(1 for r in rows if float(r["gc_pause_ms"]) >= 250))
    return sum(counts) / len(counts)


base_stalls, opt_stalls = stalls("baseline"), stalls("optimized")

TEXT, TEXT2 = "#f2f6fa", "#9fb3c8"
ACCENT, ACCENT2, WARN = "#38bdf8", "#00c2a0", "#e76624"   # sky / aqua / orange (dark-surface steps)

fig = plt.figure(figsize=(12.54, 12.54), dpi=100)
bg = fig.add_axes([0, 0, 1, 1]); bg.set_xlim(0, 1); bg.set_ylim(0, 1); bg.axis("off")
# Deep-sea vertical gradient.
grad = [[i / 255] for i in range(256)]
bg.imshow(grad, extent=[0, 1, 0, 1], aspect="auto", origin="lower",
          cmap=matplotlib.colors.LinearSegmentedColormap.from_list("sea", ["#02060c", "#06192b", "#0b3150"]))
# Sonar rings from the lower right, and drifting bubbles.
for r, a in ((0.25, 0.20), (0.42, 0.13), (0.60, 0.08), (0.80, 0.05)):
    bg.add_patch(Circle((0.92, 0.10), r, fill=False, lw=2, ec=ACCENT, alpha=a))
random.seed(7)
for _ in range(55):
    x, y, s = random.random(), random.random(), random.uniform(0.002, 0.009)
    bg.add_patch(Circle((x, y), s, fill=False, lw=1, ec="#bfe9ff", alpha=random.uniform(0.08, 0.25)))

# Header.
BOLD = lambda w, c: [pe.withStroke(linewidth=w, foreground=c)]
GLOW = lambda c: [pe.withStroke(linewidth=10, foreground=c, alpha=0.18), pe.withStroke(linewidth=2.2, foreground=c)]
bg.add_patch(FancyBboxPatch((0.06, 0.905), 0.355, 0.042, boxstyle="round,pad=0.004,rounding_size=0.02", fc="#0e2a44", ec=ACCENT, lw=1.5))
bg.text(0.075, 0.926, f"Barotrauma 1.15 · LuaCs · v{version}", color=ACCENT, fontsize=17, va="center")
bg.text(0.06, 0.80, "深潜稳帧", color=TEXT, fontsize=100, va="center", path_effects=BOLD(3.2, TEXT) + [pe.withStroke(linewidth=9, foreground=ACCENT, alpha=0.06)])
bg.text(0.062, 0.715, "REBOUND GUARD", color=ACCENT, fontsize=48, va="center", path_effects=BOLD(1.8, ACCENT))
bg.text(0.064, 0.66, "Performance & Anti-Rubberband · 联机优化 · 防回弹", color=TEXT2, fontsize=21, va="center")

# Hero stat cards.
cards = [(pct("alloc_mb_per_s"), "内存分配", "Allocation"), (pct("gc_pause_ms"), "GC 暂停", "GC pause"), (pct("max_update_ms"), "卡顿尖峰", "Worst tick")]
for i, (value, cn, en) in enumerate(cards):
    x = 0.06 + i * 0.305
    bg.add_patch(FancyBboxPatch((x, 0.43), 0.27, 0.18, boxstyle="round,pad=0.006,rounding_size=0.025", fc="#081c30", ec="#1f4d73", lw=1.5, alpha=0.92))
    color = ACCENT2 if i == 0 else ACCENT
    bg.text(x + 0.135, 0.545, f"{value:.0f}%", color=color, fontsize=66, ha="center", va="center", path_effects=GLOW(color))
    bg.text(x + 0.135, 0.468, f"{cn}  {en}", color=TEXT, fontsize=18, ha="center", va="center")

# GC stall strip: freezes per round, baseline vs optimized.
bg.text(0.06, 0.375, "服务端大卡顿（GC ≥ 250 ms）每局次数", color=TEXT, fontsize=19, va="center")
for row, (label, value, color) in enumerate((("原版", base_stalls, WARN), ("深潜稳帧", opt_stalls, ACCENT))):
    y = 0.325 - row * 0.05
    bg.text(0.06, y, label, color=TEXT2, fontsize=17, va="center")
    width = 0.55 * value / max(base_stalls, opt_stalls)
    bg.add_patch(FancyBboxPatch((0.2, y - 0.015), width, 0.03, boxstyle="round,pad=0,rounding_size=0.012", fc=color, ec="none"))
    bg.text(0.2 + width + 0.015, y, f"{value:g} 次", color=TEXT, fontsize=17, va="center")

# Feature chips.
chips = ["Lua 事件零分配", "防回弹修正", "标签索引", "碰撞体双更新修复", "中文状态窗口 rg"]
x = 0.06
for chip in chips:
    w = 0.022 + 0.0195 * len(chip)
    bg.add_patch(FancyBboxPatch((x, 0.135), w, 0.045, boxstyle="round,pad=0.003,rounding_size=0.02", fc="#0e2a44", ec="#2b6a99", lw=1.2))
    bg.text(x + w / 2, 0.1575, chip, color=TEXT, fontsize=15, ha="center", va="center")
    x += w + 0.014
bg.text(0.06, 0.085, "客户端 + 服务端 · 不降频不减效果 · 指纹校验，冲突自动回退原版 · F3 输入 rg 看实时数据", color=TEXT2, fontsize=16, va="center")
bg.text(0.06, 0.045, "实测：原版专用服务端 1.15.33.2 + LuaCs 1.0.121 + T.S.M MISSIONS，同种子 A/B，空闲潜艇；数据与脚本公开于 GitHub",
        color="#6f86a0", fontsize=11.5, va="center")
fig.savefig(out)
print("wrote", out, "stalls", base_stalls, opt_stalls)
