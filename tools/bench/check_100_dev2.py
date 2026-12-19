"""Recompute dev2 paired update, lifecycle and CPU measurements from sanitized exports."""
import csv
import re
import statistics as stats
from datetime import datetime
from pathlib import Path

DATA = Path(__file__).resolve().parents[2] / "docs/bench-data/ra-100-dev2"
OLD = {"OldDense32", "RepeatOld32"}
FINAL = {"Crew16", "Crew32", "Dense32"}
PAIRED = FINAL | {"Full16", "Full32", "Loose32"}


def read(name):
    return (DATA / name).read_text(encoding="utf-8-sig")


def rows(name):
    return list(csv.DictReader(read(name).splitlines()))


def paired(tag, paths):
    data = rows(tag + "-steps.csv")
    assert len(data) == 192 and "[step-pairs] done" in paths, tag
    for name in ("ItemDispatch", "RemovalQueue", "CrewCandidates", "ItemCreation"):
        assert f"[step-pairs] {name} installed=True" in paths, tag
    for key in ("typesActive", "defaultsActive"):
        assert f"[step-pairs] {key}=True" in paths, tag
    assert f"[step-pairs] native loop eligible={tag not in FINAL}" in paths, tag
    for i, row in enumerate(data):
        assert int(row["period"]) == i // 4 and int(row["block"]) == i % 4
        assert row["mode"] == "ABBA"[i % 4] and row["steps"] == "12"
    for col in ("total_ms", "bytes"):
        values = [float(r[col]) for r in data]
        a = [(p + s) / 24 for p, s in zip(values[::4], values[3::4])]
        b = [(q + r) / 24 for q, r in zip(values[1::4], values[2::4])]
        assert min(a + b) > 0
        diffs = [(y / x - 1) * 100 for x, y in zip(a, b)]
        lo, med, hi = stats.quantiles(diffs, n=4)
        print(f"  {col}/step  {stats.mean(a):.4f} -> {stats.mean(b):.4f}  median {med:+.3f}%"
              f"  IQR {lo:+.2f}..{hi:+.2f}%  lower {sum(v < 0 for v in diffs)}/48")


def run(tag, n, loose):
    start, stop, clients, samples = read(tag+"-period.txt").splitlines()
    assert int(clients) == n and datetime.fromisoformat(start) < datetime.fromisoformat(stop)
    log = read(tag+"-clients.txt").splitlines()
    assert len(log) == int(samples) and f" live={n} " in log[-1]
    assert all("disconnects=0 last_error=none" in line for line in log if "last_error=" in line)
    build = read(tag+"-build.txt")
    version = 1 if tag in OLD else 2
    assert f"build=v11540-dev-1000-{version}; game=1.15.40.0; role=server; profile=optimized" in build
    metrics = rows(tag+".csv")
    assert metrics and all(r["game"] == "1.15.40.0" and r["role"] == "server" for r in metrics)
    assert all(int(v) == 0 for r in metrics for k, v in r.items() if "mismatch" in k)
    scene = read(tag+"-scene.txt")
    paths = read(tag+"-paths.txt")
    assert "Selected sub: Azimuth" in scene and f"queued {loose} loose items" in scene
    if tag in FINAL or tag == "RepeatDense32":
        assert "item property defaults: installed" in paths and "component types: installed" in paths
        assert "live item dispatch: installed" in paths and "removal queue: installed" in paths
        assert all("crew Get" + key + ": installed" in paths for key in ("Items", "Hulls", "Gaps", "Waypoints", "Walls"))
    if loose == 4500:
        assert "rgstress humans 12" in paths and "crew protection enabled" in paths
        assert f"characters={n+12} alive={n+12} enabled=12" in scene and "fire: 155/s" in scene
    if n == 3:
        assert "Run LocalMods/TSM/Lua/Autorun/" in paths and "using compatibility paths" in paths
        assert "component types: native" in paths and "item property defaults: installed" in paths
        assert "fire: 18/s" in scene and "tsm_12g" in scene
    warnings = rows(tag+"-warnings.csv") if (DATA/(tag+"-warnings.csv")).exists() else []
    assert all(int(r["client_list"]) > int(r["limit"]) and r["positions"] == r["chat"] == "0" for r in warnings)
    fired = max(map(int, re.findall(r"fired_spawned=(\d+)", scene)), default=0)
    print(f"{tag} dev{version} live={n} fired={fired} packet warnings={len(warnings)}")
    if tag in PAIRED:
        paired(tag, paths)
    if loose == 8000 or tag == "ProfileCrew":
        peaks = re.findall(r"peakQueue step=\d+ ms=([\d.]+).*? queue=1/([\d.]+)/(\d+) createIn=(\d+)/([\d.]+)/(\d+)", paths)
        peak, queue, _, count, ms, size = max(peaks, key=lambda p: int(p[3]))
        assert int(count) == (8458 if loose == 8000 else 4764)
        print(f"  step={peak} ms queue={queue} ms createIn={count} {ms} ms {int(size)/2**20:.2f} MiB")
        return float(peak), int(size)


def history():
    tag = "LongDev2"
    assert "v11540-dev-1000-2" in read(tag+"-build.txt")
    assert "history target reached" in read(tag+"-scene.txt")
    network = read(tag+"-network.txt")
    checks = [line for line in network.splitlines() if "NetworkIntegrity cursor=" in line]
    assert checks and "invalid=0 restarts=0" in checks[-1] and "observerFailed=False" in checks[-1]
    assert all(int(v) == 0 for r in rows(tag+".csv") for k, v in r.items() if "mismatch" in k)
    main = read(tag+"-clients.txt").splitlines()
    assert any("live=3 " in s for s in main)
    assert all("disconnects=0 last_error=none" in s for s in main if "last_error=" in s)
    replay = read(tag+"-replay.txt").splitlines()
    assert len(replay) == 2
    for i in range(2):
        name = f"{tag}-visit{i}"
        log = read(name + ".txt")
        n, first = map(int, re.search(r"\[history\] frozen=(\d+) firstLive=(\d+)", log).groups())
        assert 64950 <= n <= 65535
        assert f"transition received={n} expected={n} firstLive={first} " in log
        assert "live=1 " in log and all("disconnects=0 last_error=none" in s for s in log.splitlines() if "last_error=" in s)
        segs = rows(name+".csv")
        last = 0
        for j, row in enumerate(segs):
            frozen, start, count, drop, end = map(int, row.values())
            if j == len(segs)-1:
                assert last == n and frozen == 0
                last = (first-1) % 65536
            else:
                assert frozen == n
            assert drop == int(i == 0 and j == 2)
            if not drop:
                for event in range(start, start+count):
                    if event % 65536 == (last + 1) % 65536:
                        last = event % 65536
            assert last == end
        assert replay[i] == (f"ClientEventReceive: {name}.csv frozen={n} firstLive={first} "
                             f"segments={len(segs)} drops={1-i} liveLast={last} dispatcher=ok")
        print(replay[i])


def timing():
    data = rows("timings.csv")
    for role in ("Client", "Server"):
        checks = read(role + "-check.txt")
        assert all(s in checks for s in ("745 live", "6000 mixed", "89 types", "1280 independent", "teardown passed", "independent fallback for hulls"))
        cases = {"itemDefaults", "enqueue1024", "sleep8192"}
        if role == "Client":
            assert "948480 references" in checks and "100 changing views" in checks and "256 shadow" in checks
            cases.update({"background4096", "reuse256", "reuse2048", "change256", "change2048",
                          "shadow96", "shadow384", "shadow768"})
        tests = [r for r in data if r["role"] == role]
        assert len(tests) == 6 * len(cases)
        for case in sorted(cases):
            def values(mode):
                group = [r for r in tests if r["case"] == case and r["enabled"] == str(mode)]
                assert sorted(r["run"] for r in group) == ["1", "2", "3"]
                assert all(int(r["iterations"]) > 0 and float(r["us"]) > 0 for r in group)
                return stats.median(float(r["us"]) for r in group), stats.median(float(r["bytes"]) for r in group)
            (a, x), (b, y) = values(False), values(True)
            print(f"{role} {case}  {a:.3f} -> {b:.3f} us  {(b/a-1)*100:+.2f}%  {x:g} -> {y:g} B")


if __name__ == "__main__":
    print("Development trials, excluded from final estimates")
    for trial in ("Full16", "Full32", "Loose32", "Mod3", "ProfileCrew"):
        run(trial, 3 if trial == "Mod3" else 32 if trial.endswith("32") else 16,
            350 if trial == "Mod3" else 8000 if trial == "Loose32" else 4500)
    print("Final tests")
    run("Crew16", 16, 4500)
    run("Crew32", 32, 4500)
    run("TsmDev2", 3, 350)
    for new, old in (("Dense32", "OldDense32"), ("RepeatDense32", "RepeatOld32")):
        t, size = run(new, 32, 8000)
        ref, base = run(old, 32, 8000)
        print(f"  dev2 vs dev1 burst change  step {(t/ref-1)*100:+.2f}%  createIn bytes {(size/base-1)*100:+.2f}%")
    history()
    timing()
