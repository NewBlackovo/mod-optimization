#!/usr/bin/env python3
"""Markdown table of a stress_summary.py JSON (for docs). Usage: python3 -I stress_table.py STRESS.json"""
import json
import sys

NAMES = {"creatures": "60 只怪物", "humans": "40 个人形 AI", "afflictions": "25 人 × 大量病症",
         "projectiles": "射弹 40 发/秒", "mixed": "混合", }
METRICS = [("avg_update_ms", "平均每 tick"), ("p95_update_ms", "P95"), ("p99_update_ms", "P99"),
           ("alloc_mb_per_s", "内存分配 MB/s"), ("gc_pause_ms", "GC 暂停 ms/10s")]

data = json.load(open(sys.argv[1]))
print("| 场景 | 轮数 | " + " | ".join(t for _, t in METRICS) + " | 卡顿窗口 ≥100 ms | 最慢一帧 ms |")
print("| --- | --- |" + " --- |" * (len(METRICS) + 2))
for key, scen in data.items():
    b, o = scen.get("baseline"), scen.get("optimized")
    if not (b and o):
        continue
    cells = []
    for m, _ in METRICS:
        ch = (o[m] - b[m]) / b[m] * 100 if b[m] else 0
        cells.append(f"{b[m]:.2f} → {o[m]:.2f}（{ch:+.0f}%）")
    print(f"| {NAMES.get(key, key)} | {b['runs']}+{o['runs']} | " + " | ".join(cells) +
          f" | {b['stall_windows']}/{b['windows']} → {o['stall_windows']}/{o['windows']} | {b['worst_tick_ms']:.0f} → {o['worst_tick_ms']:.0f} |")
