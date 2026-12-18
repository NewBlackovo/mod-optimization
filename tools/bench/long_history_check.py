"""Offline consistency checks for redacted dev5 loopback trials. Python 3.8+."""
import csv
from pathlib import Path
import re

root = Path(__file__).resolve().parents[2] / "docs/bench-data/ra-0512"


def lines(name):
    return (root / name).read_text(encoding="utf-8-sig").splitlines()


def rows(name):
    return list(csv.DictReader(lines(name)))


def values(line):
    return dict(re.findall(r"(\w+)=([^ ;]+)", line))


def require(ok, detail):
    if not ok:
        raise ValueError(detail)


def one(seq):
    (value,) = seq
    return value


def trace(file, end, first):
    last = drops = 0
    parts = rows(file)
    for i, part in enumerate(parts):
        frozen, start, count, discard, expected = map(int, part.values())
        require(count in range(1, 256) and discard in (0, 1), file)
        if i == len(parts)-1:
            require(frozen == 0 and last == end and not discard, file+" early transition")
            last = (first-1) % 65536
        else:
            require(frozen == end, file+" frozen count changed")
        drops += discard
        if not discard:
            for offset in range(count):
                if (start+offset) % 65536 == (last+1) % 65536:
                    last = (last+1) % 65536
        require(last == expected, (file, i, last, expected))
    require(parts and drops == int(file.endswith("visit0.csv")), file+" injection")
    return len(parts)


def history(tag):
    network = lines(tag+"-network.txt")
    version = {"LongRC":"rc-0512-1","LongBase2":"dev-0512-4"}.get(tag,"dev-0512-5")
    require("build=v11540-"+version+";" in one(lines(tag+"-build.txt")),tag+" build")
    mode = [values(s) for s in network if "NetworkIntegrity cursor=" in s][-1]
    residents = [values(s) for s in lines(tag+"-clients.txt") if " last_error=" in s]
    if tag in ("LongBase2", "LongRC"):
        expected = ["end", "exit"] if tag=="LongRC" else ["exit"]
        require(lines(tag+"-teardown.txt")[:len(expected)]==expected, tag+" teardown")
        require(residents[-1]["last_error"] == "Lab03:" and
                "ServerShutdown" in lines(tag+"-clients.txt")[-1], "expected driver teardown")
        residents.pop()
    require(residents[-1]["live"] == "3" and all(s["disconnects"] == "0" for s in residents), tag)
    observers = 2 if tag == "LongPair" else 1
    for i in range(observers):
        prefix = tag+f"-visit{i}"
        client = lines(prefix+".txt")
        samples = [values(s) for s in client if " last_error=" in s]
        require(samples and all(s["disconnects"] == "0" and s["last_error"] == "none" for s in samples), prefix)
        if tag == "LongBase2":
            stalled = [values(s) for s in network if s.startswith("t=") and "slot=3 " in s]
            require(stalled and all(s["mid"] == "True" and int(s["frozen"]) > 32768 and
                    int(s["ack"]) == int(s["selected"]) == 0 for s in stalled), tag)
            require(len(samples) >= 4 and all(s["live"] == s["events"] == "0" for s in samples), tag)
            print(tag, "stalled", stalled[-1]["frozen"], samples[-1]["t"], "ack=0 selected=0")
            continue
        require(mode["longHistory"] == "True" and mode["observerFailed"] == "False" and
                int(mode["nativeProgress"]) >= observers and int(mode["invalid"]) == 0, tag)
        header = one(values(s) for s in client if s.startswith("[history] frozen="))
        end, first = int(header["frozen"]), int(header["firstLive"])
        require(32768 < end <= 65535, prefix)
        live = [values(s) for s in network if s.startswith("t=") and " mid=False " in s and
                f" frozen={end} firstLive={first} " in s]
        acks = [int(s["ack"]) for s in live]
        require(len(set(acks)) >= 2 and 0 < (acks[-1]-acks[0]) % 65536 < 32768, prefix+" server ACK")
        require(all(s["history"] == str(end) for s in samples if s["live"] == "1") and
                samples[-1]["live"] == "1", prefix)
        time = next(s["t"] for s in samples if s["live"] == "1")
        segments = "-"
        if tag != "Long35":
            handoff = one(values(s) for s in client if s.startswith("[history] transition"))
            require(int(handoff["received"]) == int(handoff["expected"]) == end, prefix)
            time = handoff["elapsedMs"]+"ms"
            if i == 0:
                gap = one(values(s) for s in client if "dropSegment=" in s)
                require(int(gap["start"]) > 1 and int(gap["count"]) > 0, prefix)
                require(int(mode["passes"]) >= 1, prefix+" no retry")
            if tag != "Long58Drop":
                segments = trace(prefix+".csv", end, first)
        if tag == "LongPair":
            require(first > 64000 and 0 < acks[-1] < 32768, prefix+" no wrap")
        if tag == "LongRC":
            require(int(mode["pinned"]) == 1 and "prefix_enabled=False" in "\n".join(network), tag+" settings")
        if tag == "LongEdge":
            require(int(mode["pinned"]) == 1 and int(mode["continued"]) > 0, tag+" continuation")
            require(any(s.startswith("t=") and " mid=True " in s and int(values(s)["history"]) > 65535
                        for s in network), tag+" did not cross during sync")
        print(prefix, "frozen", end, "firstLive", first, "live", time, "final sampled ACK", acks[-1],
              "segments", segments, "continued", mode.get("continued","-"))


def lifecycle(tag):
    raw = lines(tag+"-lifecycle.txt")
    require(any("ItemLifecycle active" in s for s in raw), tag+" inactive")
    series = rows(tag+".csv")
    windows = [s for s in "\n".join(raw).split(" step health: ")[1:]]
    require(len(series) == len(windows) and len(windows) > 2, tag+" missing data")
    peak = (0,)
    for i, (metric, window) in enumerate(zip(series, windows), 1):
        records = window.splitlines()
        health = values(records[0])
        coarse = one(s for s in records if " worst step subsystem ms:" in s)
        entry = [s.split(" ItemLifecycle ")[1] for s in records if " ItemLifecycle " in s]
        def sample(key):
            return values(one(s for s in entry if s.startswith(key+" ")))
        total, worst = sample("total"), sample("worst")
        require(total["step"] == health["measured_steps"] and total["slow"] == health["steps_over_16_667ms"], i)
        require(int(total["slow"]) == int(total["omitted"]) + sum(s.startswith("slow ") for s in entry), i)
        require(abs(float(worst["ms"])-float(metric["max_update_ms"])) < .0011, i)
        require(worst["gcDelta"] == health["worst_step_gc_collection_count_delta"], i)
        for key, name in (("map", "MapEntity.UpdateAll"), ("world", "World.Step")):
            require(name+"="+worst[key].split("/")[1] in coarse, (tag,i,key))
        for key, field in (("peakMap","map"), ("peakBytes","map"), ("peakQueue","queue")):
            index = 2 if key=="peakBytes" else 1
            cost = float(sample(key)[field].split("/")[index])
            require(cost >= float(worst[field].split("/")[index]), (tag,i,key))
        peak = max(peak, (float(worst["ms"]), i, worst["map"], worst["queue"], worst["createIn"]))
    require(int(peak[4].split("/")[0]) >= 1200, "missing batch")
    print(tag, "windows",len(series),"peak(ms,window,map,queue,createIn)",peak)


if __name__ == "__main__":
    for tag in ("LongBase2", "Long35", "Long58Drop", "LongPair", "LongEdge", "LongRC"):
        history(tag)
    lifecycle("Churn1")
    for build in ("dev5","rc1"):
        for role in ("server","client"):
            require("success=True; errors=0" in lines(build+"/"+role+"-compile.txt")[0],build)
        require(sum("dispatcher=ok" in line for line in lines(build+"/client-smoke.txt"))==(4 if build=="rc1" else 2),build)
        require(sum("long history:" in line for line in lines(build+"/server-eventtest.txt"))==2,build)
    print("dev5 and rc1 server, client and trace regressions OK")
