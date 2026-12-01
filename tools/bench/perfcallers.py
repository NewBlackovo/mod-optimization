#!/usr/bin/env python3
"""Direct callers / callees of functions in a `perf script -F comm,tid,time,ip,sym` dump.

Usage: python3 -I perfcallers.py STACKS_FILE PATTERN [PATTERN ...]
For each regex PATTERN: samples whose stack contains a matching frame (outermost match),
the share of the dump, and the most frequent direct callers and direct callees.
"""
import re
import sys
from collections import Counter

def clean(s):
    s = re.sub(r"\[(OptimizedTier1|Optimized|QuickJitted|Tier0|Tier1|OptimizedTier1OSR)\]", "", s)
    s = re.sub(r"\b(instance|valuetype|class) ", "", s)
    s = re.sub(r"\[(DedicatedServer|System\.Private\.CoreLib|MonoMod\.Utils)\] ", "", s)
    s = s.replace("dynamicClass::", "")
    return s[:150]

stacks, cur = [], []
for line in open(sys.argv[1], errors="ignore"):
    if not line.strip():
        if cur: stacks.append(cur); cur = []
        continue
    if line.startswith((" ", "\t")):
        parts = line.strip().split(" ", 1)
        cur.append(clean(parts[1]) if len(parts) > 1 else "?")
if cur: stacks.append(cur)
total = len(stacks)
for pat in sys.argv[2:]:
    rx = re.compile(pat)
    hits, callers, callees = 0, Counter(), Counter()
    for st in stacks:  # st[0] = leaf
        idx = [i for i, f in enumerate(st) if rx.search(f)]
        if not idx: continue
        hits += 1; i = idx[-1]
        callers[st[i + 1] if i + 1 < len(st) else "(root)"] += 1
        callees[st[i - 1] if i > 0 else "(self)"] += 1
    print(f"=== {pat}: {hits} samples = {100.0 * hits / max(total, 1):.1f}% of {total}")
    for f, n in callers.most_common(6): print(f"   caller {100.0 * n / max(hits, 1):5.1f}%  {f}")
    for f, n in callees.most_common(8): print(f"   callee {100.0 * n / max(hits, 1):5.1f}%  {f}")
