"""Summarize matched, healthy loopback loads, using complete 10 s windows only."""
from pathlib import Path
from datetime import datetime, timedelta
import csv
import re
import sys
from statistics import median

DATA = Path(__file__).resolve().parents[2] / "docs/bench-data/ra-100-dev3"


def timestamp(value):
    return datetime.fromisoformat(value.replace("Z", "+00:00"))


def summarize(tag):
    def lines(suffix):
        return (DATA / (tag+suffix)).read_text(encoding="utf-8-sig").splitlines()

    def need(value, message):
        if not value:
            raise ValueError(tag + " " + message)

    paired = tag.startswith("Pair3")
    build_id = "3" if paired or tag.startswith("Off3") else tag[1]
    label = "v11540-rc-0516-4" if tag.startswith("RC4") else "v11540-dev-1000-" + build_id
    profile = "baseline" if tag.startswith("Off3") else "optimized"
    start, end, count, samples = lines("-steady.txt" if paired else "-period.txt")
    start, end, count = timestamp(start), timestamp(end), int(count)
    build = lines("-build.txt")
    need(len(build) == 1 and f"build={label}; game=1.15.40.0; role=server; profile={profile}" in build[0], "build")
    clients = lines("-clients.txt")[:int(samples)]
    need(f" live={count} " in clients[-1] and all("disconnects=0 last_error=none" in s for s in clients if "disconnects=" in s), "progress")
    commands = lines("-commands.txt")
    dense = "rgstress loose 8000" in commands
    scene = lines("-scene.txt")
    expect = count if dense else count+12
    if not dense:
        for command in ("[RGStress] crew protection enabled", "rgstress loose 4500", "rgstress humans 12", "rgstress fire 155"):
            need(command in commands, command)
        need(any(f"characters={expect} alive={expect} enabled=12 " in row and
                 re.search(r"fired_spawned=[1-9]", row) for row in scene), "AI and fire")
    need(any("loose: queued "+("8000" if dense else "4500")+" loose items" in row for row in scene), "spawn")

    paths = lines("-paths.txt")
    health = [s for s in paths if " step health:" in s]
    rows = []
    for parts in csv.reader(lines(".csv")):
        if parts[0] == "utc":
            header = parts
        else:
            need(len(parts)==len(header),"metrics row")
            rows.append(dict(zip(header,parts)))
    need(len(rows) == len(health), "window alignment")
    windows = []
    for r, s in zip(rows, health):
        stop = timestamp(r["utc"])
        duration = float(r["wall_s"])
        need(abs((timestamp(s.split()[0])-stop).total_seconds()) < 1, "step alignment")
        if stop-timedelta(seconds=duration) < start or stop > end:
            continue
        need(int(r["characters"]) == expect and int(r["items"]) >= (8000 if dense else 4500), "load changed")
        step, spikes = (int(re.search(key+r"=(\d+)", s)[1]) for key in ("measured_steps", "steps_over_50ms"))
        need(abs(step-duration*float(r["updates_per_s"])) < 1, "steps")
        update = float(r["avg_update_ms"])
        net = float(r["net_ms_per_s"]) * duration/step
        windows.append(dict(tag=tag, utc=r["utc"], seconds=duration, steps=step,
                            tps=step/duration, sim=float(r["sim_per_wall"]), update=update, net=net,
                            combined=update+net, net_ms_s=float(r["net_ms_per_s"]),
                            alloc_kib=float(r["alloc_mb_per_s"])*1024*duration/step,
                            p99=float(r["p99_update_ms"]), spikes=spikes, items=int(r["items"])))
    need(len(windows) >= 2, "not enough complete windows")
    steps = sum(r["steps"] for r in windows)
    seconds = sum(r["seconds"] for r in windows)
    avg = lambda key: sum(r[key]*r["steps"] for r in windows)/steps
    p99 = median(r["p99"] for r in windows)
    warnings = DATA/(tag+"-warnings.csv")
    packets = list(csv.DictReader(lines("-warnings.csv"))) if warnings.exists() else []
    mismatch = sum(float(val or "0") for r in rows for k,val in r.items() if "mismatch" in k or k.endswith("_failed"))
    need(mismatch == 0, "verification failed")
    burst = max(float(row["max_update_ms"]) for row in rows if timestamp(row["utc"])<=end)
    queues = [m for s in paths if " ItemLifecycle worst " in s and
              (m:=re.search(r" queue=1/([\d.]+)/(\d+) createIn=(\d+)/([\d.]+)/(\d+)",s))]
    queue=max(queues,key=lambda m: float(m[1]),default=None)
    if dense:
        need(queue and int(queue[3])>=8000,"missing queue capture")
    effects=[k.removesuffix("_calls") for k in rows[0] if k.startswith("effect_") and k.endswith("_calls")]
    for r in rows:
        for k in effects:
            calls,hits,fallback = (int(r[k+"_"+field]) for field in ("calls","hits","fallback"))
            need(0<=hits<=calls and calls==hits+fallback, "counter arithmetic "+k)
    final_fire = max(int(m[1]) for s in scene if (m:=re.search(r"fired_spawned=(\d+)",s)))
    result = dict(tag=tag, build=label, profile=profile, workload="dense" if dense else "crew", peers=count, windows=len(windows),
                  steps=steps, seconds=seconds, tps=steps/seconds,
                  sim=sum(r["sim"]*r["seconds"] for r in windows)/seconds, update=avg("update"),
                  net=avg("net"), combined=avg("combined"), alloc_kib=avg("alloc_kib"),
                  net_ms_s=sum(r["net_ms_s"]*r["seconds"] for r in windows)/seconds,
                  final_fire=final_fire,
                  p99_median=p99, over50=sum(r["spikes"] for r in windows),
                  over50_per_1000=sum(r["spikes"] for r in windows)*1000/steps,
                  over50_per_100k=sum(r["spikes"] for r in windows)*100000/steps,
                  max_all_ms=burst, queue_peak_ms=float(queue[1]) if queue else "",
                  queue_alloc_mib=int(queue[2])/1048576 if queue else "",
                  created=int(queue[3]) if queue else "",
                  create_ms=float(queue[4]) if queue else "",
                  create_alloc_mib=int(queue[5])/1048576 if queue else "",
                  packet_warnings=len(packets),
                  roster_over_limit=sum(int(p["client_list"]) > int(p["limit"]) for p in packets))
    return result, windows


def main():
    tags = sys.argv[1:] or sorted([p.name.removesuffix("-period.txt") for p in DATA.glob("D[23]*-period.txt")] +
                                [p.name.removesuffix("-steady.txt") for p in DATA.glob("Pair3Crew*-steady.txt")] +
                                [p.name.removesuffix("-period.txt") for pat in ("RC4Crew","Off3Crew")
                                 for p in DATA.glob(pat+"*-period.txt")])
    runs, windows = [], []
    for tag in tags:
        result, raw = summarize(tag)
        runs.append(result)
        windows.extend(raw)
        print(" ".join(f"{k}={v:.3f}" if isinstance(v,float) else f"{k}={v}" for k,v in result.items()))
    if not sys.argv[1:]:
        for name, rows in (("runs",runs), ("windows",windows)):
            with (DATA/(name+".csv")).open("w",encoding="utf-8",newline="") as out:
                writer=csv.DictWriter(out,fieldnames=rows[0].keys(),lineterminator="\n")
                writer.writeheader()
                for row in rows:
                    writer.writerow({k:round(v,5) if isinstance(v,float) else v for k,v in row.items()})


if __name__ == "__main__":
    main()
