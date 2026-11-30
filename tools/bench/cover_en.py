#!/usr/bin/env python3
"""English Workshop cover (1254x1254) from measured stress-test data only.

Usage: python3 -I cover_en.py DATA_DIR OUT.png [version]
DATA_DIR = docs/bench-data/stress-0.4.4 (summary_desktop.json, summary_long.json,
summary_cloud.json, long_projectiles/run*_{baseline,optimized}.csv + .measure_start).
Hero: per-10-s server tick time of the 8-minute projectile round, vanilla vs Rebound Guard
(one axis, both lines direct-labelled). Tiles: numbers read from the summaries.
Dark surface #081a2c; vanilla = #e76624, Rebound Guard = #338ced (validated pair).
"""
import csv
import datetime
import json
import os
import random
import sys

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.font_manager import FontProperties
from matplotlib.patches import Circle, FancyBboxPatch
from matplotlib import patheffects as pe

data_dir, out = sys.argv[1], sys.argv[2]
version = sys.argv[3] if len(sys.argv) > 3 else "0.4.4"
F = "/usr/share/fonts/opentype/inter/"
BLACK, XB, BOLD, SEMI, MED = (FontProperties(fname=F + n) for n in
    ("InterDisplay-Black.otf", "Inter-ExtraBold.otf", "Inter-Bold.otf", "Inter-SemiBold.otf", "Inter-Medium.otf"))

SURFACE, PANEL, EDGE = "#081a2c", "#0b2238", "#1f4d73"
TEXT, TEXT2, TEXT3 = "#f2f6fa", "#9fb3c8", "#6f86a0"
ACCENT = "#38bdf8"
BASE, OPT = "#e76624", "#338ced"


def load(name):
    return json.load(open(os.path.join(data_dir, name)))


def stamp(text):
    return datetime.datetime.fromisoformat(text.replace("Z", "+00:00")[:26] + "+00:00").timestamp()


def series(profile):
    d = os.path.join(data_dir, "long_projectiles")
    path = next(p for p in sorted(os.listdir(d)) if p.endswith(f"_{profile}.csv"))
    start = float(open(os.path.join(d, path[:-4] + ".measure_start")).read())
    xs, ys = [], []
    for r in csv.DictReader(open(os.path.join(d, path))):
        if r.get("utc") in (None, "utc") or float(r["wall_s"]) < 9:
            continue
        t0 = stamp(r["utc"]) - float(r["wall_s"])
        if t0 < start - 1:
            continue
        xs.append((stamp(r["utc"]) - start) / 60)
        ys.append(float(r["avg_update_ms"]))
    return xs, ys


desk, long_r, cloud = load("summary_desktop.json"), load("summary_long.json"), load("summary_cloud.json")
lb, lo = long_r["projectiles"]["baseline"], long_r["projectiles"]["optimized"]
pct = lambda b, o: (o - b) / b * 100
scen = [k for k in desk if "baseline" in desk[k] and "optimized" in desk[k]]
stalls_b = sum(desk[k]["baseline"]["stall_windows"] for k in scen)
stalls_o = sum(desk[k]["optimized"]["stall_windows"] for k in scen)
alloc = sum(pct(desk[k]["baseline"]["alloc_mb_per_s"], desk[k]["optimized"]["alloc_mb_per_s"]) for k in scen) / len(scen)
cb, co = cloud["creatures"]["baseline"], cloud["creatures"]["optimized"]
bx, by = series("baseline")
ox, oy = series("optimized")

fig = plt.figure(figsize=(12.54, 12.54), dpi=100)
bg = fig.add_axes([0, 0, 1, 1]); bg.set_xlim(0, 1); bg.set_ylim(0, 1); bg.axis("off")
bg.imshow([[i / 255] for i in range(256)], extent=[0, 1, 0, 1], aspect="auto", origin="lower",
          cmap=matplotlib.colors.LinearSegmentedColormap.from_list("sea", ["#01060d", SURFACE, "#0c3354"]))
for r, a in ((0.20, 0.18), (0.34, 0.11), (0.50, 0.06), (0.68, 0.035)):
    bg.add_patch(Circle((0.95, 0.95), r, fill=False, lw=1.8, ec=ACCENT, alpha=a))
random.seed(5)
for _ in range(45):
    bg.add_patch(Circle((random.random(), random.random()), random.uniform(0.002, 0.008), fill=False, lw=1, ec="#bfe9ff", alpha=random.uniform(0.06, 0.22)))
GLOW = lambda c, w=14: [pe.withStroke(linewidth=w, foreground=c, alpha=0.07), pe.withStroke(linewidth=w * 0.45, foreground=c, alpha=0.12), pe.Normal()]

# Header.
bg.add_patch(FancyBboxPatch((0.055, 0.918), 0.40, 0.04, boxstyle="round,pad=0.004,rounding_size=0.02", fc="#0e2a44", ec=ACCENT, lw=1.4))
bg.text(0.255, 0.938, f"BAROTRAUMA 1.15  ·  LUACS  ·  v{version}", color=ACCENT, fontproperties=SEMI, fontsize=16, ha="center", va="center")
bg.text(0.05, 0.835, "REBOUND GUARD", color=TEXT, fontproperties=BLACK, fontsize=86, va="center", path_effects=GLOW(ACCENT, 18))
bg.text(0.053, 0.765, "PERFORMANCE  &  ANTI-RUBBERBAND", color=ACCENT, fontproperties=XB, fontsize=27, va="center")
bg.text(0.053, 0.727, "Client + server  ·  behaviour-equivalent  ·  auto-fallback on conflicts", color=TEXT2, fontproperties=MED, fontsize=17, va="center")

# Hero chart panel.
bg.add_patch(FancyBboxPatch((0.05, 0.315), 0.90, 0.375, boxstyle="round,pad=0.006,rounding_size=0.022", fc=PANEL, ec=EDGE, lw=1.5, alpha=0.93))
bg.text(0.075, 0.66, "NO MORE LAG CREEP", color=TEXT, fontproperties=BLACK, fontsize=30, va="center")
bg.text(0.075, 0.628, "Server tick time, 8-minute projectile stress test (real dedicated server, every 10 s)", color=TEXT2, fontproperties=MED, fontsize=14.5, va="center")
ax = fig.add_axes([0.105, 0.355, 0.70, 0.245])
ax.set_facecolor("none")
ymax = max(max(by), max(oy)) * 1.15
import numpy as np
gx = np.linspace(max(bx[0], ox[0]), min(bx[-1], ox[-1]), 400)
gb, go = np.interp(gx, bx, by), np.interp(gx, ox, oy)
ax.fill_between(gx, gb, go, where=gb > go, color=BASE, alpha=0.30, lw=0, interpolate=True)
ax.plot(bx, by, color=BASE, lw=3.2, solid_capstyle="round")
ax.plot(ox, oy, color=OPT, lw=3.6, solid_capstyle="round", path_effects=[pe.withStroke(linewidth=10, foreground=OPT, alpha=0.22), pe.Normal()])
ax.set_xlim(0, max(bx[-1], ox[-1])); ax.set_ylim(0, ymax)
ax.set_yticks([10, 20]); ax.set_yticklabels(["10 ms", "20 ms"])
ax.set_xticks(range(0, int(max(bx[-1], ox[-1])) + 1, 2)); ax.set_xticklabels([f"{m} min" for m in range(0, int(max(bx[-1], ox[-1])) + 1, 2)])
for lab in ax.get_xticklabels() + ax.get_yticklabels():
    lab.set_fontproperties(MED); lab.set_fontsize(13); lab.set_color(TEXT3)
ax.tick_params(length=0, pad=6)
ax.grid(axis="y", color="#24476a", lw=1, alpha=0.6)
for s in ax.spines.values(): s.set_visible(False)
# Direct labels at the line ends (identity never colour-alone).
fx = fig.add_axes([0.805, 0.355, 0.13, 0.245]); fx.set_xlim(0, 1); fx.set_ylim(0, ymax); fx.axis("off")
fx.text(0.06, by[-1], f"VANILLA\n{by[0]:.0f} → {max(by):.0f} ms", color=TEXT, fontproperties=BOLD, fontsize=15, va="center", linespacing=1.25)
fx.plot([0, 0.04], [by[-1], by[-1]], color=BASE, lw=3)
fx.text(0.06, oy[-1] - ymax * 0.02, f"REBOUND\nGUARD\n~{sum(oy[2:]) / len(oy[2:]):.0f} ms flat", color=TEXT, fontproperties=BOLD, fontsize=15, va="center", linespacing=1.25)
fx.plot([0, 0.04], [oy[-1], oy[-1]], color=OPT, lw=3)

# Stat tiles.
tiles = [
    (f"{pct(lb['avg_update_ms'], lo['avg_update_ms']):.0f}%", "AVERAGE TICK", "8-min projectile round"),
    (f"{pct(lb['p95_update_ms'], lo['p95_update_ms']):.0f}%", "P95 TICK", "8-min projectile round"),
    (f"{stalls_b} → {stalls_o}", "LAG SPIKES ≥100 ms", "5 stress tests, 10-s windows"),
    (f"{cb['worst_tick_ms']:.0f}→{co['worst_tick_ms']:.0f}", "WORST FRAME (ms)", "large-cache cloud server"),
]
for i, (value, title, note) in enumerate(tiles):
    x = 0.05 + i * 0.228
    bg.add_patch(FancyBboxPatch((x, 0.10), 0.21, 0.175, boxstyle="round,pad=0.005,rounding_size=0.02", fc=PANEL, ec=EDGE, lw=1.4, alpha=0.93))
    bg.text(x + 0.105, 0.212, value, color=TEXT, fontproperties=BLACK, fontsize=44 if len(value) <= 5 else 34, ha="center", va="center", path_effects=GLOW(OPT, 12))
    bg.text(x + 0.105, 0.148, title, color=ACCENT, fontproperties=XB, fontsize=14.5, ha="center", va="center")
    bg.text(x + 0.105, 0.121, note, color=TEXT2, fontproperties=MED, fontsize=12, ha="center", va="center")

bg.text(0.05, 0.062, f"Also: managed allocation {alloc:.0f}% on average across monster, bot, affliction, projectile and mixed stress tests.",
        color=TEXT2, fontproperties=MED, fontsize=13.5, va="center")
bg.text(0.05, 0.034, "Vanilla 1.15.33.2 dedicated server + LuaCs, same seed, vanilla/mod alternated, desktop-sized GC. Raw data and scripts on GitHub.",
        color=TEXT3, fontproperties=MED, fontsize=12, va="center")
fig.savefig(out, facecolor=SURFACE)
print("wrote", out)
