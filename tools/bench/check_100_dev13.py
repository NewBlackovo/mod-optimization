"""Replay dev13 public measurements using only the Python standard library."""
import csv
import hashlib
import json
import runpy
import zipfile
from pathlib import Path
from statistics import mean, median

ROOT = Path(__file__).resolve().parents[2]
DATA = ROOT / "docs/bench-data/ra-100-dev13"
LAB = Path(__file__).with_name("vanilla324")
fixed = runpy.run_path(str(LAB/"fixed.py"))
require, stats = fixed["require"], fixed["stats"]
BUILD = "v11541-dev-1000-13"
SHA = "4beafd2f836e4384cf0bf3413073fe63912f1ab65e2953563edff072f165506b"


def offline():
    with (DATA/"linux-checks.csv").open(encoding="ascii") as f:
        rows = list(csv.DictReader(f))
    for version in ("40","41"):
        def group(name):
            return [r for r in rows if r["version"] == version and r["run"] == name]
        host = group("host-dev13")
        guest = group("guest-2")
        require(len(host) == len(guest) == len(set(r["test"] for r in host)) == 12 and
                set(r["test"] for r in host) == set(r["test"] for r in guest), "incomplete target")
        require(not any(int(r["failed"]) for r in host) and
                [r["test"] for r in guest if int(r["failed"])] == ["eventtest"], "missing initial outcome")
        for r in rows:
            require((r["failed"] == "0") == (r["result"] == "pass"), "inconsistent exit status")
        print("Linux target",version,"Windows host 12/12, first guest 11/12")
        for r in rows:
            if r["version"] != version or "final" not in r["run"]:
                continue
            if r["result"] == "pass":
                require(r["pause_rejected"] == r["append_control"] == "1", "missing controls")
            print(r["run"],r["result"],"verified untouched",r["confirmed_untouched"],
                  "non-verified fallbacks",r["unverified_fallbacks"])


def network():
    package = ROOT / "release/1.15.41/RuntimeAccelerator-1.0.0-dev13.zip"
    require(hashlib.sha256(package.read_bytes()).hexdigest() == SHA, "wrong package")
    digest = hashlib.sha256()
    with zipfile.ZipFile(package) as z:
        require(len(z.namelist()) == 127 and z.testzip() is None, "package integrity")
        for f in sorted((name for name in z.namelist() if "/CSharp/" in name and name.endswith(".cs")),key=str.lower):
            digest.update(f.split("/CSharp/",1)[1].encode()+b"\0")
            digest.update(hashlib.sha256(z.read(f).replace(b"\r\n",b"\n")).digest())
    for tag, n, rounds in (("16",16,1),("32",32,1),("cross",32,2)):
        run = json.loads((DATA/f"net{tag}.json").read_text())
        require(run["source"] == digest.hexdigest() and run["build"] == BUILD, "wrong C# source")
        require(run["walk"] and run["peers"] == run["last"]["live"] == run["last"]["minRoster"] == n
                and run["notices"] == n*rounds and run["disconnects"] == run["invalid_rosters"] == 0,
                "client or roster failure")
        require(all(run["load_range"][key] == [n,n] for key in ("characters","alive","enabled"))
                and run["load_range"]["active_projectiles"][0] > 0 and run["full_loose_pool"]
                and run["missing_morphine"] == 0 and run["seconds"] >= 36*rounds, "load")
        windows = run["windows"]
        require(sum(w["roster_sent"] for w in windows) == run["last"]["separate"], "lost roster")
        require(all(w[k] == 0 for k in ("ri_mismatch","es_mismatch","lw_mismatch","roster_wire_over",
                                        "effect_wheel_hits") for w in windows), "mismatch or untrusted wheel")
        if rounds == 2:
            require(run["phases"] == ["lobby","game"]*2 and len(run["round_seconds"]) == 2 and
                    min(run["round_seconds"]) >= 36, "missing round")
            require(all(w["period"] == w["ret_round"] for w in windows if w["inside"]), "round counters")
        for number in range(rounds+1):
            selected = [w for w in windows if not number or w.get("period",int(w["inside"])) == number]
            keys = ("ri_checked","es_checked","lw_checked","ri_late","ri_live_passes")
            counts = {k: sum(w[k] for w in selected) for k in keys}
            require(all(counts[k] > 0 for k in keys if k != "ri_late"), "inactive comparison")
            print(tag, number or "all", len(selected), counts)


def micro():
    with (DATA/"tag-study.csv").open(encoding="ascii") as f:
        trials = list(csv.DictReader(f))
    require(len(trials) == 800, "expected four complete runs")
    for i in range(7,11):
        for scenario in ("repeat","mixed","dynamic","dense","short"):
            rows = [r for r in trials if int(r["run"]) == i and r["scenario"] == scenario]
            require(len(rows) == 40 and len(set(r["matches"] for r in rows)) == 1, "changed output")
            for j, r in enumerate(rows):
                active = r["arm"] == "B" and scenario not in ("dense","short")
                require(r["arm"] == "ABBA"[j%4] and int(r["trial"]) == j and int(r["calls"]) == 8192
                        and int(r["queries"]) == (8192 if active else 0) and int(r["elapsed"]) > 0
                        and int(r["frequency"]) > 0 and int(r["bytes"]) >= 0, "bad trial")
            ns = [1e9*int(r["elapsed"])/int(r["frequency"])/int(r["calls"]) for r in rows]
            delta = [100*(1-(ns[k+1]+ns[k+2])/(ns[k]+ns[k+3])) for k in range(0,40,4)]
            print(i, scenario, "median block reduction %", round(median(delta),2),
                  "wins", sum(x > 0 for x in delta), "of 10")


def sample(name):
    meta = json.loads((DATA/f"{name}.frames.json").read_text())
    frames = fixed["read"](DATA/f"{name}.frames.csv")
    ra = name.startswith("a")
    require(meta["activity"] and meta["lua"] and meta["projectep"] != ra and meta["priority_disabled"] != ra
            and meta["warmup"] == 120 and meta["ticks"] == len(frames) == 1000 and
            meta["build"] == (BUILD if ra else None) and meta["revision"] == ("c2f136acb6" if ra else "7777f82")
            and meta["channel"] == ("ReleaseWindows" if ra else "UnstableWindows"), "setup "+name)
    for kind in ("world","activity","host"):
        extra = fixed["read_extra"](DATA/f"{name}.{kind}.csv",kind,len(frames))
        for row, more in zip(frames,extra):
            row.update(more)
    require(all(r["awake"] <= r["world"] and r["thread_cycles"] > 0 for r in frames), "invalid host counts")
    if ra:
        with (DATA/f"{name}.counters.csv").open(encoding="ascii") as f:
            last = list(csv.DictReader(f))[-1]
        require(min(int(last[k]) for k in ("ai_capture_scans_total","ai_item_scans_total")) > 0
                and int(last["ai_tag_screen_queries_total"]) == 0, "wrong experimental features")
    return frames


def compare():
    groups = {}
    for arm in "ad":
        files = sorted(DATA.glob(arm+"[0-9].frames.csv"))
        require(files and [p.name for p in files] == [f"{arm}{i+1}.frames.csv" for i in range(len(files))],
                "missing runs")
        groups[arm] = [sample(f"{arm}{i+1}") for i in range(len(files))]
    require(len(groups["a"]) == len(groups["d"]) == 4, "incomplete four-pair comparison")
    fields = ("targets","joints","contacts","touching","awake","movable","probe_ns","thread_cycles")
    def prefix(rows):
        return next((i for i,r in enumerate(rows) if (r["live"],r["enabled"],r["items"],r["physics"],r["world"])
                     != (324,324,5680,15615,16015)), len(rows))
    common = min(prefix(run) for runs in groups.values() for run in runs)
    require(common > 0, "no shared starting state")
    print("shared population and body counts through", common)
    for count in sorted({1000,common}, reverse=True):
        results = {}
        pairs = {}
        for arm, runs in groups.items():
            table = []
            for i, run in enumerate(runs,1):
                rows = run[:count]
                s = stats(rows)
                cols = {k:s[k] for k in ("tps","p95","p99","maximum","main_B_per_tick","gc_ms","over_100","over_150","over_250")}
                cols["peak_mib"] = round(max(max(r["rss_before"],r["rss_after"]) for r in rows)/2**20,2)
                for key in fields:
                    cols[key] = round(mean(r[key] for r in rows),2)
                table.append(cols)
                print(arm+str(i), "prefix", prefix(run), "ticks", count, cols)
            results[arm] = {k:round(median(row[k] for row in table),3) for k in table[0]}
            pairs[arm] = table
            print(arm,"medians",results[arm])
            print(arm,"tail totals",{k:sum(row[k] for row in table) for k in table[0] if k.startswith("over_")})
        print("RA vs Dev %, lower cost is negative",
              {k:round(100*(v/results["d"][k]-1),2) for k,v in results["a"].items()
               if results["d"][k] and not k.startswith("over_")})
        for metric in ("tps","p99","main_B_per_tick"):
            a, d = ([r[metric] for r in pairs[k]] for k in "ad")
            print(metric, "paired changes %", [round(100*(x/y-1),2) for x,y in zip(a,d)],
                  "excluding pair 3 for sensitivity only %",
                  round(100*(median(a[:2]+a[3:])/median(d[:2]+d[3:])-1),2))


if __name__ == "__main__":
    offline()
    network()
    runpy.run_path(str(LAB/"tags.py"),run_name="__main__")
    micro()
    compare()
