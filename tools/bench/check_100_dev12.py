"""Recompute the 1.15.41 AI study. Dev, Release, ablation and long runs stay separate."""
import csv
from hashlib import sha256
import json
from pathlib import Path
import runpy
from statistics import mean, median
from tempfile import TemporaryDirectory
from xml.etree import ElementTree
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
fixed = runpy.run_path(str(Path(__file__).with_name("vanilla324") / "fixed.py"))
data = fixed["DATA"]
require = fixed["require"]
build = "v11541-dev-1000-12"
zip_path = ROOT / "release/1.15.41/RuntimeAccelerator-1.0.0-dev12.zip"
digest = sha256(zip_path.read_bytes()).hexdigest()
require(digest in (ROOT / "docs/RA-1.0.0-dev12.md").read_text(encoding="utf8"), "unrecorded package")
with ZipFile(zip_path) as archive:
    base = "Runtime Accelerator 1.0.0-dev12/"
    meta = json.loads(archive.read(base + "PUBLIC-PACKAGE.json"))
    manifest = ElementTree.fromstring(archive.read(base + "filelist.xml"))
    require(meta["file_id"] == manifest.attrib["steamworkshopid"] == "3848036735", "Workshop ID")
    require(meta["build"] == build, "build")
    require(len(archive.namelist()) == len(meta["files"]) + 1 == 126, "package size")
    for entry in meta["files"]:
        path = entry["path"]
        require(".." not in path and not path.startswith("/") and not path.lower().endswith((".dll", ".exe", ".sav")), "payload")
        require(sha256(archive.read(base + path)).hexdigest().upper() == entry["sha256"], "stale " + path)
print("package", digest)


def inventory_check():
    audit = runpy.run_path(str(Path(__file__).with_name("collection_scope.py")))["inventory"]
    observed = json.loads((data/"collection.json").read_text())["inventory"]
    require(observed["absent"] + observed["present"] == observed["reference"] == 189, "collection size")
    require(observed["identical_complete"] <= observed["multiple"] <= observed["present"], "invalid coverage")
    with TemporaryDirectory() as tmp:
        folder = Path(tmp)
        a,b = folder/"a", folder/"b"
        ids = folder/"ids"
        ids.write_text("1 2 3 4 5 6")
        for src in (a,b):
            for i in range(1,6):
                path = src/str(i)/"filelist.xml"
                path.parent.mkdir(parents=True)
                key = 9 if i==5 and src==b else i
                version = "old" if i==2 and src==a else "new"
                value = ("AA" if src==a else "aa") if i!=2 else ("BB" if src==a else "AA")
                if src==a and i==3:
                    value = ""
                xml = f'<contentpackage SteamWorkshopID="{key}" ModVersion="{version}" ExpectedHash="{value}"/>'
                path.write_text("<" if i==4 and src==b else xml)
        check = audit([a,b],ids)
        require(check["valid_by_cache"] == [5,3] and check["absent"] == check["invalid_files"] ==
                check["mismatched_ids"] == check["missing_hash"] == check["identical_complete"] ==
                check["version_conflict"] == check["hash_conflict"] == 1 and check["different_metadata"] == 2,
                "cache metadata regression")
    print("inventory", observed)


def sample(name, steps):
    p = data / (name + ".frames.csv")
    rows = fixed["read"](p)
    meta = json.loads(p.with_suffix(".json").read_text())
    require(len(rows) == meta["ticks"] == steps and meta["warmup"] == 120, "incomplete " + name)
    dev = name[0] in "nme"
    revision = "7777f82" if dev else "2d3e9ea" if name.startswith("p") else "c2f136acb6"
    require(meta["revision"] == revision, "wrong target " + name)
    require(meta["channel"] == ("UnstableWindows" if dev else "ReleaseWindows"), "channel")
    ep = dev or name.startswith("p")
    require(meta["projectep"] == ep and meta["lua"] == (name[0] not in "np"), "loader " + name)
    require(meta["build"] == (None if ep else "v11541-dev-1000-11" if name[0]=="b" else build), "wrong build")
    prefix = rows[:1000] if steps > 1024 else rows
    require(all((r["live"], r["enabled"]) == (324,324) for r in prefix), "not fully active " + name)
    require(("arm" in rows[0]) == name.startswith("x"), "mixed design")
    if name[0] in "cxrd":
        with (data / (name + ".counters.csv")).open() as stream:
            counters = list(csv.DictReader(stream))
        for k in ("ai_capture_scans_total","ai_item_scans_total"):
            values = [int(row[k]) for row in counters]
            require(values == sorted(values) and values[-1] > 0, "inactive " + k)
    return rows


def peak_sample(name):
    meta = json.loads((data / (name+".frames.json")).read_text())
    return round(max(s[-1] for s in meta["samples"])/2**20, 2)


def diagnose():
    rows = sample("diag", 1000)
    host = fixed["read_extra"](data/"diag.host.csv", "host", len(rows))
    print("diagnostic only", fixed["stats"](rows))
    print("thread_cpu_ms", sum(r["thread_cpu_ms"] for r in host), "process_faults", sum(r["process_faults"] for r in host))
    for r in sorted(rows, key=lambda r:-r["interval_ms"])[:5]:
        print("slow step", r["tick"], r["interval_ms"], r["work_ms"], r["gc_pause_ms"], host[r["tick"]-1])
    with (data/"diag.systems.csv").open() as f:
        systems = list(csv.DictReader(f))
    # Window one includes setup. Do not combine nested callbacks with their parent.
    for target in ("Character.UpdateAll","World.Step","MapEntity.UpdateAll","Ragdoll.UpdateAll",
                   "Character.UpdateAnimAll","EnemyAIController.Update","HumanAIController.Update"):
        points = [r for r in systems if r["system"] == target and 2 <= int(r["window"]) <= 5]
        require(len(points) == 4, "missing system timing")
        total = sum(float(r["avg_ms"])*int(r["calls"]) for r in points)
        print(target, "approx ms per step", round(total/sum(int(r["calls"]) for r in systems
              if r["system"] == "World.Step" and 2 <= int(r["window"]) <= 5),3))


def with_lua():
    print("loader pilot", fixed["stats"](sample("m1",1000)))
    names = ("r1", "e1", "e2", "r2")
    series = {name:sample(name,1000) for name in names}
    census = {name:fixed["read_extra"](data/(name+".world.csv"), "world",1000) for name in names}
    def departure(row):
        return (row["items"], row["physics"], row["world"]) != (5680, 15615, 16015)
    prefixes = {name:next((i for i,r in enumerate(rows) if departure(r)), len(rows))
                for name,rows in census.items()}
    common = min(prefixes.values())
    require(common > 0, "workload diverged at start")
    print("unchanged world prefix", prefixes)
    for name, rows in series.items():
        host = fixed["read_extra"](data/(name+".host.csv"), "host", len(rows))
        print(name, "full", fixed["stats"](rows))
        print(name, "matched", fixed["stats"](rows[:common]), "thread cpu ms",
              round(sum(s["thread_cpu_ms"] for s in host[:common]),3), "process faults",
              sum(s["process_faults"] for s in host[:common]), "Mcycles per tick",
              round(mean(s["thread_cycles"] for s in host[:common])/1e6, 1), "peak MiB",
              round(max(max(s["rss_before"],s["rss_after"]) for s in host[:common])/2**20,2))
    scores = {name:fixed["stats"](rows[:common]) for name,rows in series.items()}
    print("matched arithmetic mean change %", {field:round(100*(
        mean(scores[x][field] for x in ("r1","r2"))/mean(scores[x][field] for x in ("e1","e2"))-1),2)
        for field in ("tps","seconds","p95","p99","main_B_per_tick","gc_ms")})


def historical():
    for variant in ("ra", "pep"):
        with (data.parent/"ra-100-324"/(variant+".csv")).open() as stream:
            rows = list(csv.DictReader(stream))[:1001]
        starts = [float(x["elapsed_ms"]) for x in rows]
        intervals = [b-a for a,b in zip(starts, starts[1:])]
        order = sorted(range(1000), key=intervals.__getitem__)
        tail = order[989]
        print("Linux", variant, "p99_ms", round(intervals[tail], 3), "tick", tail+1,
              "partial_ms", rows[tail]["work_ms"], "over150", sum(t>150 for t in intervals),
              "over150_excess_ms", round(sum(max(t-150,0) for t in intervals), 2))


def network(new, walk=False):
    for n in (16,32):
        prefix = "walk-" if walk else "v12-" if new else ""
        info = json.loads((data / (prefix + f"net{n}.json")).read_text())
        require(info["walk"] == walk, "input setting")
        require(info["load_range"]["enabled"] == ([n,n] if walk else [0,0]), "character activity")
        require(info["load_range"]["alive"] == [n,n] and info["load_range"]["fired_spawned"][0] > 0, "load")
        expected = "f5de728695a71d34526b438d2dccb3296154f611ad597b72e46f8a37b31692ab" if new else (
                   "b5e6a0b59d2edca6b13821280b70bc956284c1a1d82a5c2a52aaab9bc607eb41")
        require(info["source"] == expected, "unexpected C# source")
        print("network", n, "walk", walk, "enabled", info["load_range"]["enabled"])
        require(info["peers"] == info["notices"] == info["last"]["live"] == info["last"]["minRoster"] == n, "roster")
        require(info["disconnects"] == info["invalid_rosters"] == 0, "connection")
        require(info["build"] == (build if new else "v11541-dev-1000-11") and info["seconds"] >= 36, "fixture")
        require(info["full_loose_pool"] == new and info["missing_morphine"] == int(not new), "fixture pool")
        for inside in (False, True):
            windows = [w for w in info["windows"] if w["inside"] or not inside]
            require(all(w[k] == 0 for w in windows for k in ("ri_mismatch", "es_mismatch", "lw_mismatch", "roster_wire_over")), "mismatch")
            keys = ("ri_live_passes","ri_checked","es_checked","lw_checked","effect_wheel_hits","effect_wheel_calls","roster_sent")
            counts = {k:sum(w[k] for w in windows) for k in keys}
            require(all(counts[k] > 0 for k in keys[:4]), "no check")
            if not inside:
                require(counts["roster_sent"] == info["last"]["separate"], "roster send/receive")
            print(info["build"], n, "inside" if inside else "all", len(windows), counts)


def compare():
    names = ("seconds","tps","p50","p95","p99","maximum","main_B_per_tick","gc_ms")
    results = {}
    runs = {}
    for variant in "bpnc":
        sequence = (1,2,3,5,6) if variant in "nc" else (1,2,3)
        group = runs[variant] = [fixed["stats"](sample(variant+str(i),1000)) for i in sequence]
        results[variant] = {k:median(v[k] for v in group) for k in names}
        print(variant, "runs", len(group), results[variant], "sampled peak MiB",
              median(peak_sample(variant+str(i)) for i in sequence))
    for variant in ("b","n"):
        pairs = list(zip(runs["c"], runs[variant]))
        print("c vs", variant, "matched median change %", {k:round(100*(
              median(c[k] for c,v in pairs)/median(v[k] for c,v in pairs)-1),2) for k in names})
        print("by pair", {k:[round(100*(c[k]/v[k]-1),2) for c,v in pairs] for k in names})
        print("wins", {k:sum(c[k]>v[k] if k=="tps" else c[k]<v[k] for c,v in pairs) for k in names})
    for variant in ("n","c"):
        print(variant, "over threshold", {k:sum(d[k] for d in runs[variant]) for k in runs[variant][0] if k.startswith("over_")})
    arms = sample("x1",1024)
    fixed["reductions"](arms)
    long_runs = {v:sample(v+"4",3000) for v in "bcn"}
    common = min(next((i for i,r in enumerate(rows) if r["enabled"]!=324),len(rows))
                 for rows in long_runs.values())
    for variant, rows in long_runs.items():
        print(variant+"4", "fully enabled prefix", next((i for i,r in enumerate(rows) if r["enabled"]!=324),len(rows)),
              "mean enabled", round(mean(r["enabled"] for r in rows),2), fixed["stats"](rows))
        print(variant+"4", "common prefix", fixed["stats"](rows[:common]))


if __name__ == "__main__":
    inventory_check()
    historical()
    network(False)
    network(True)
    network(True, walk=True)
    compare()
    diagnose()
    with_lua()
