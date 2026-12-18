#!/usr/bin/env python3
"""Summarize campaign_load.sh output ([RGTime] lines).

Usage: python3 -I load_summary.py RUN_DIR [RUN_DIR ...]
Each load segment runs from its trigger to the next "MARK Round started":
  initial = new campaign (first "Starting a new round")
  leave   = "MARK leave outpost" (outpost -> connection level, crew spawns on the sub)
  dock    = "MARK teleported and docked" (dock at the end outpost -> next outpost/station)
  settle  = "Ending the round" after "MARK user:settle" -> top-level GameServer.EndGame returns
  reload  = start of MultiPlayerCampaign.LoadCampaign after "MARK user:reload" -> next round started
Per segment: total wall time, top-level timed phases (depth 0) with their children, the summed
frequent calls, and "untimed" = wall time not covered by any top-level phase (fixed waits,
coroutine yields, network/lobby steps, Lua round hooks, ...).
"""
import os
import re
import statistics
import sys

LINE = re.compile(r"\[RGTime\] t=(?P<t>[\d.]+)(?: mono=[\d.]+)? (?P<indent> *)(?P<rest>.*)$")
TIMED = re.compile(r"(?P<name>\S+) (?P<ms>[\d.]+) ms$")
SUM = re.compile(r"\(sum\) (?P<name>\S+) x(?P<n>\d+) (?P<ms>[\d.]+) ms")


def segments(path):
    segs, cur = [], None
    for raw in open(path, errors="ignore"):
        if "(sum)" in raw:
            m = SUM.search(raw)
            if cur and m:
                s = cur["sums"].setdefault(m["name"], [0, 0.0]); s[0] += int(m["n"]); s[1] += float(m["ms"])
            continue
        m = LINE.search(raw)
        if not m:
            continue
        t, rest, depth = float(m["t"]), m["rest"], len(m["indent"]) // 2
        if rest.startswith("MARK"):
            kind = ("leave" if "leave outpost" in rest else "dock" if "teleported and docked" in rest else
                    "settle" if "user:settle" in rest else "reload" if "user:reload" in rest else
                    "initial" if "Starting a new round" in rest and not segs and cur is None else None)
            if kind:
                cur = {"kind": kind, "start": t, "phases": [], "sums": {}, "items": None}
            elif "Ending the round" in rest and cur and cur["kind"] == "settle" and not cur.get("anchored"):
                cur["start"] = t; cur["anchored"] = True   # the script waits ~1 s before "end"
            elif "Round started" in rest and cur:
                cur["end"] = t
                im = re.search(r"items=(\d+)", rest); cur["items"] = int(im[1]) if im else None
                segs.append(cur); cur = None
            continue
        tm = TIMED.match(rest)
        if cur and tm:
            cur["phases"].append((depth, tm["name"], float(tm["ms"]), t))
            # "reload": the script spends ~5 s typing the lobby prompts; start when LoadCampaign starts.
            if cur["kind"] == "reload" and depth == 0 and tm["name"].startswith("MultiPlayerCampaign.LoadCampaign") and not cur.get("anchored"):
                cur["start"] = t - float(tm["ms"]) / 1000; cur["anchored"] = True
            # "settle out" (end the campaign round) is over when the top-level EndGame returns.
            if cur["kind"] == "settle" and depth == 0 and tm["name"].startswith("GameServer.EndGame"):
                cur["end"] = t; segs.append(cur); cur = None
    return segs


def main():
    for run in sys.argv[1:]:
        print(f"===== {os.path.basename(os.path.normpath(run))}")
        by_kind = {}
        for s in segments(os.path.join(run, "rgtime.log")):
            total = (s["end"] - s["start"]) * 1000
            top = sum(ms for d, _, ms, _ in s["phases"] if d == 0)
            by_kind.setdefault(s["kind"], []).append(total)
            print(f"-- {s['kind']:<7} total {total/1000:6.2f} s  timed top-level {top/1000:5.2f} s  untimed {max(0, total-top)/1000:5.2f} s  items_after={s['items']}")
            for d, name, ms, _ in s["phases"]:
                if d <= 2 and ms >= 50:
                    print(f"     {'  ' * d}{name:<52}{ms:9.1f} ms")
            for name, (n, ms) in sorted(s["sums"].items(), key=lambda p: -p[1][1]):
                if ms >= 20:
                    print(f"     (sum) {name:<46} x{n:<6}{ms:9.1f} ms  ({ms / max(n, 1):.3f} ms each)")
        for kind, vals in by_kind.items():
            print(f"   mean {kind}: {statistics.fmean(vals)/1000:.2f} s over {len(vals)}")


if __name__ == "__main__":
    main()
