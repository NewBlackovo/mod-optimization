"""Allowlist aggregate counts from completed loopback/run.py exercises. No raw packets."""
import argparse
import csv
import json
import re
from datetime import datetime, timedelta
from pathlib import Path


def extract(root):
    cross = (root / "rounds-complete.txt").is_file()
    if cross:
        rounds, peers, lines = map(int, (root/"rounds-complete.txt").read_text().splitlines())
        with (root/"rounds.csv").open(encoding="ascii") as f:
            rows = list(csv.DictReader(f))
        if (rounds < 2 or len(rows) != rounds or (root/"period.txt").exists() or
                any(int(r["bots"]) != peers or int(r["round"]) != i for i,r in enumerate(rows,1))):
            raise ValueError("incomplete round sequence")
        periods = [(datetime.fromisoformat(r["start"]),datetime.fromisoformat(r["end"])) for r in rows]
        if any(a >= b or (i and a <= periods[i-1][1]) for i,(a,b) in enumerate(periods)):
            raise ValueError("overlapping rounds")
    else:
        begin, end, peers, lines = (root / "period.txt").read_text().splitlines()
        rounds, peers = 1, int(peers)
        periods = [(datetime.fromisoformat(begin), datetime.fromisoformat(end))]
    start = periods[0][0]
    log = (root / "server.txt").read_text(encoding="utf8", errors="replace")
    bot = (root / "bots.txt").read_text(encoding="utf8", errors="replace").splitlines()[:int(lines)]
    if len(bot) != int(lines) or not (root / "source.sha256").is_file():
        raise ValueError("incomplete test")
    if "[lab] loopback only" not in log or log.count("[RGStress] test harness loaded") != 1:
        raise ValueError("missing private test harness")
    if not all(k in log for k in ("LuaCs running state entered", "LocalMods/TSM/Lua/", "LocalMods/PerfFix/Lua/")):
        raise ValueError("unexpected script scope")
    if "[RGStress] loose: queued 650 loose items" not in log or "[RGStress] fire: 34/s, cap 400, zone in, ids tsm_" not in log:
        raise ValueError("wrong fixture")
    source = (root/"source.sha256").read_text().strip()
    if not re.fullmatch("[0-9a-f]{64}", source):
        raise ValueError("invalid source id")
    flag = root/"walk.txt"
    walk = flag.read_text().strip() if flag.is_file() else "0"
    if walk not in ("0", "1"):
        raise ValueError("unknown input setting")
    loads = [dict((k,int(v)) for k,v in re.findall(r"(\w+)=(\d+)", r))
             for r in log.splitlines() if r.startswith("[RGStress] characters=")]
    # The harness retains its cumulative fired count across round transitions.
    loaded = [r for r in loads if r["active_projectiles" if cross else "fired_spawned"] > 0]
    if not loaded or not all(r["characters"] == peers and r["alive"] == peers for r in loaded):
        raise ValueError("unexpected character or projectile count")
    build, = re.findall(r"^\[ReboundGuard\] loaded; .*?build=(v\d+-dev-\d+-\d+);", log, re.M)
    samples = [r for r in bot if " last_error=" in r]
    if not samples or any("disconnects=0 last_error=none" not in r or "badRoster=0 " not in r for r in samples):
        raise ValueError("protocol error or disconnect")
    last = {k: int(v) for k, v in re.findall(r"(\w+)=(\d+)\b", samples[-1])}
    if not all(last[k] == peers for k in ("live", "connected", "ingame", "minRoster")):
        raise ValueError("incomplete progress")
    slots = sorted(int(m[1]) for r in bot if (m := re.match(r"^\[round-load\] slot=(\d+) ", r)))
    if slots != sorted(list(range(peers))*rounds):
        raise ValueError("bad round notice coverage")
    seconds = [(b-a).total_seconds() for a,b in periods]
    result = dict(build=build, source=source, walk=walk=="1", peers=peers, seconds=round(sum(seconds),3),
                  load_range={k:[min(r[k] for r in loaded), max(r[k] for r in loaded)]
                              for k in ("characters","alive","enabled","active_projectiles","fired_spawned","items")},
                  notices=len(slots), disconnects=0, invalid_rosters=0,
                  last={k: last[k] for k in ("live", "minRoster", "separate", "events")},
                  missing_morphine=log.count('identifier "morphine") not found'),
                  full_loose_pool=bool(re.search(r"loose: queued 650 loose items in \d+ hulls; prefabs=19/19", log)),
                  windows=[])
    if cross:
        phase = []
        for sample in samples:
            fields = {k:int(v) for k,v in re.findall(r"(\w+)=(\d+)\b",sample)}
            state = "game" if fields["ingame"] == fields["live"] == peers else "lobby" if fields["lobby"] == peers else None
            if state and (not phase or phase[-1] != state):
                phase.append(state)
        if (phase != ["lobby","game"]*rounds or log.count("GameServer.EndGame/4") < rounds-1 or
                len(re.findall(r"loose: queued 650 loose items in \d+ hulls; prefabs=19/19",log)) != rounds or
                log.count("[RGStress] fire: 34/s, cap 400, zone in, ids tsm_") != rounds):
            raise ValueError("missing lobby, gameplay or stress phase")
        result.update(phases=phase, round_seconds=[round(t,3) for t in seconds])
    counts = ("ri_checked ri_mismatch ri_late ri_live_passes ri_direct es_checked es_mismatch "
              "lw_checked lw_mismatch roster_sent roster_wire_over roster_wire_max event_index_max_unique "
              "effect_recipients_calls effect_recipients_hits effect_wheel_calls effect_wheel_hits "
              "effect_stream_calls effect_stream_hits effect_payload_calls effect_payload_hits dispatch_entries").split()
    durations = "wall_s avg_net_ms p99_net_ms max_net_ms np_ms gc_pause_ms working_set_mb".split()
    metrics, = root.glob("*_metrics.csv")
    with metrics.open(encoding="utf-8-sig") as f:
        for row in csv.DictReader(f):
            end = datetime.fromisoformat(row["utc"].replace("Z", "+00:00"))
            window = {k:int(row[k]) for k in counts}
            window.update({k:float(row[k]) for k in durations})
            window["end_s"] = round((end-start).total_seconds(), 4)
            match = next((i for i,(a,b) in enumerate(periods,1)
                          if a <= end-timedelta(seconds=window["wall_s"]) and end <= b),0)
            window["inside"] = match > 0
            if cross:
                window.update(period=match, ret_round=int(row["ret_round"]), ret_full_gc_index=int(row["ret_full_gc_index"]))
            result["windows"].append(window)
    if cross and {w["period"] for w in result["windows"] if w["inside"]} != set(range(1,rounds+1)):
        raise ValueError("round missing a complete window")
    if not any(w["inside"] for w in result["windows"]):
        raise ValueError("no complete measurement window")
    return result


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("run", type=Path)
    print(json.dumps(extract(p.parse_args().run), allow_nan=False, indent=2))
