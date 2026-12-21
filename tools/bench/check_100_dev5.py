"""Verify dev5 archives and anonymous synthetic evidence. Python 3.11+, standard library only."""
import csv
import json
import re
from datetime import datetime, timedelta
from hashlib import md5, sha256
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile

REPO = Path(__file__).resolve().parents[2]
DATA = REPO / "docs/bench-data/ra-100-dev5"
BUNDLES = {
    4: "1ccfe41d01df4ed1a429a062819a1eecc06221c80b2e6d0954cdfd3ae5675a43",
    5: "aac2e122b51cf550bb496e739aacfea75945347d7b141b611939e9e3ab150c9f",
}


def check(ok, note):
    if not ok:
        raise ValueError(note)


def get(name):
    return (DATA / name).read_text(encoding="utf-8-sig")


def bundle(version):
    path = REPO / f"release/RuntimeAccelerator-1.0.0-dev{version}.zip"
    check(sha256(path.read_bytes()).hexdigest() == BUNDLES[version], f"dev{version} package digest")
    with ZipFile(path) as z:
        files = {name.split("/", 1)[1]: z.read(name) for name in z.namelist()}
        check(len(files) == len(z.namelist()) and z.testzip() is None, "CRC or duplicate entry")
    meta = json.loads(files["PUBLIC-PACKAGE.json"])
    check(meta["build"] == f"v11540-dev-1000-{version}", "wrong label")
    check({r["path"]: r["sha256"] for r in meta["files"]} ==
          {k: sha256(v).hexdigest().upper() for k, v in files.items() if k != "PUBLIC-PACKAGE.json"}, "manifest")
    xml = ElementTree.fromstring(files["filelist.xml"])
    check(all(c.tag == "Dependency" for c in xml), "content package shape")
    game = md5((xml.attrib["name"] + xml.attrib["modversion"]).encode(), usedforsecurity=False)
    check(xml.attrib["expectedhash"] == game.hexdigest().upper(), "game expectedhash")
    if version == 5 and 'BuildLabel = "v11540-dev-1000-5"' in (
            REPO / "ReboundGuard/CSharp/Shared/Plugin.cs").read_text(encoding="utf-8-sig"):
        root = REPO / "ReboundGuard"
        check({p.relative_to(root).as_posix() for p in root.rglob("*") if p.is_file()} == set(files), "source paths")
        for k, buf in files.items():
            raw = (root / k).read_bytes()
            check((raw if k.endswith(".jpg") else raw.replace(b"\r\n", b"\n")) == buf, k)
    digest = sha256()
    for k in sorted(files, key=str.lower):
        if k.startswith("CSharp/") and k.endswith(".cs"):
            digest.update(k.removeprefix("CSharp/").encode() + b"\0")
            digest.update(sha256(files[k]).digest())
    print(f"dev{version} files={len(files)} expectedhash={game.hexdigest().upper()} source={digest.hexdigest()}")
    return set(files), digest.hexdigest()


def metrics(tag):
    return [r for r in csv.DictReader(get(tag + ".csv").splitlines()) if r["utc"] != "utc"]


def total(rows, key):
    return sum(float(r[key]) for r in rows)


def high(rows, key):
    return max(float(r[key]) for r in rows)


def connections(tag, feed, n):
    lines = get(tag + "-" + feed + ".txt").splitlines()
    check(all("disconnects=0 last_error=none" in s for s in lines), tag + " " + feed)
    parsed = [dict(re.findall(r"(\w+)=(\d+)", line)) for line in lines]
    live = [r for r in parsed if int(r["live"]) == n and int(r["ingame"]) == n]
    check(live and int(live[-1]["events"]) > 0, tag + " not live")
    if tag.startswith("Dev5"):
        check(all(r["badRoster"] == "0" for r in parsed) and int(live[-1]["minRoster"]) >= n, "incomplete roster")
    if feed != "bots":
        check(int(live[-1]["history"]) > 0, tag + " missing history")
        match = re.search(r"transition received=(\d+) expected=(\d+) firstLive=\d+ elapsedMs=(\d+)",
                          get(tag + "-" + feed + "-history.txt"))
        check(match and match[1] == match[2] == live[-1]["history"], tag + " incomplete history")
        print(f"  {feed} history-to-live-ms={match[3]} first-live-s={live[0]['t']} history={live[-1]['history']} events={live[-1]['events']}")
    return max(int(row.get("separate", 0)) for row in parsed)


def summary(tag, rows):
    seconds = total(rows, "wall_s")
    def rate(key):
        return sum(float(r[key]) * float(r["wall_s"]) for r in rows) / seconds
    print(f"  {tag} n={len(rows)} s={seconds:.2f} tps={rate('updates_per_s'):.3f} "
          f"net-ms/s={rate('net_ms_per_s'):.3f} alloc-MiB/s={rate('alloc_mb_per_s'):.3f} "
          f"net-max-ms={high(rows,'max_net_ms'):.3f} sim-max-ms={high(rows,'max_update_ms'):.3f}")


def rounds(tag, rows, n=28):
    periods = list(csv.DictReader(get(tag + "-rounds.csv").splitlines()))
    count = 5 if n == 28 else 3
    check(len(periods) == count and get(tag + "-complete.txt").splitlines()[:2] == [str(count), str(n)], tag + " rounds")
    snapshots = []
    for i, p in enumerate(periods, 1):
        start, end = (datetime.fromisoformat(p[k]) for k in ["start", "end"])
        check(p["bots"] == str(n) and int(p["round"]) == i and 27 <= (end-start).total_seconds() < 30, "period")
        eligible = []
        for r in rows:
            stop = datetime.fromisoformat(r["utc"])
            if start <= stop - timedelta(seconds=float(r["wall_s"])) and stop <= end:
                eligible.append(r)
        check(eligible and all(int(r["ret_round"]) == i for r in eligible), tag + " missing complete window")
        # One observation per round, same weight even if loading shifted CSV boundaries.
        snapshots.append(eligible[-1])
    summary("last complete 10 s per round", snapshots)
    for k in ["ret_managed_mb", "working_set_mb", "ret_full_gc_index", "ret_full_used_mb",
              "ret_full_loh_used_mb", "ret_old_alive_after_gen2", "ret_old_after_gen2"]:
        if k in rows[0]:
            print(" ", k, ", ".join(f"{float(r[k]):.2f}" for r in snapshots))
    if tag.startswith("Dev5"):
        check(len({r["ret_full_gc_index"] for r in snapshots}) == count, "stale full GC observation")


def run(tag, source, n):
    info = get(tag + "-summary.txt").splitlines()
    check(info[0].split()[-1] == source, tag + " source mismatch")
    fields = {k: int(v) for k, v in re.findall(r"(\w+)=(\d+)", info[1])}
    check(fields["clients"] == n and fields["loose"] == (5 if "Long" in tag else 3 if n == 32 else 1), tag + " load")
    check(not any(fields[k] for k in ("dropped", "not_connected", "exceptions", "slow_alerts")), tag + " server")
    rows = metrics(tag)
    check(len(rows) >= 4 and all(r["np_mask"] == "2047" and
          abs(float(r["np_ms"]) - float(r["max_net_ms"])) <= .0001 for r in rows), tag + " peak accounting")
    checks = [int(total(rows, k)) for k in ("ri_checked", "lw_checked", "es_checked")]
    check(min(checks) > 0, tag + " missing verification")
    print(tag, "warnings", fields["packets"], "validation", checks, "live-mismatch", int(total(rows, "lw_mismatch")))
    received = connections(tag, "bots", n)
    if "Join" in tag:
        received += sum(connections(tag, f"visit{i}", 1) for i in range(2))
    if tag.startswith("Dev5"):
        check(fields["packets"] == 0, tag + " packet size")
        check(all(float(r[k]) == 0 for r in rows for k in r if "mismatch" in k or k.endswith("_failed")), tag + " mismatch")
        check(all(r["np_aux_mask"] == "7" and r["roster_active"] == r["transfer_single_active"] ==
                  r["cm_active"] == "1" for r in rows), tag + " inactive route")
        sent = total(rows, "roster_sent")
        check(sent == total(rows, "roster_wire_count") and sent > 0 and not total(rows, "roster_wire_over"), tag + " route")
        check(total(rows, "roster_attempts") == sent + total(rows, "roster_inline") + total(rows, "roster_held") +
              total(rows, "roster_native"), tag + " accounting")
        print(f"  sent-in-CSV={sent:g} observed-by-bots={received} held={total(rows,'roster_held'):g} "
              f"raw-max={high(rows,'roster_raw_max'):g} envelope-max={high(rows,'roster_wire_max'):g}")
        report = next(row for row in info if row.startswith("roster installed="))
        process = {k: int(v) for k, v in re.findall(r"(\w+)=(\d+)", report)}
        check(received == process["totalSent"] > 0 and process["totalOver"] == 0, tag + " count or envelope")
        if "Long" in tag or "Join" in tag:
            check(total(rows, "transfer_completed") == total(rows, "cm_lists") == 0, tag + " changed workload")
    else:
        warnings = list(csv.DictReader(get(tag + "-warnings.csv").splitlines()))
        check(len(warnings) == fields["packets"] == fields["over_roster"] > 0 and
              all(int(w["roster"]) > 1170 for w in warnings), tag + " warning classification")
    if "Long" in tag or n == 32:
        rounds(tag, rows, n)
    else:
        summary("all CSV windows incl. startup", rows)


def main():
    old, v4 = bundle(4)
    new, v5 = bundle(5)
    check(old <= new, "removed paths")
    for target in ("linux", "windows"):
        base = "server-" + target + "-"
        check("CalculateHash PASS expectedhash=C72BB432CBD1D9D6AF667D4C82C920CC" in
              get(base + "gamehash.txt"), "native hash " + target)
        for tool, expected in [("compile", "errors=0"), ("lifecycletest", "mask=16383"),
                               ("rejoincheck", "transfer PASS native=5 optimized=1 retry=2 exhausted=5 foreign=5"),
                               ("retention3check", "rootsAfter=0/90"), ("eventtest", "cold spawn: 6 native comparisons")]:
            check(expected in get(base + tool + ".txt"), base + tool)
    check("cold sample budget count=1 extra=1 mismatch=1" in get("cold-sample.txt"), "missing negative control")
    check(total(metrics("Pilot16"), "roster_inline") > 0 and total(metrics("Pilot16"), "roster_sent") == 0, "inline path")
    for tag, version, n in [("Dev4Long28", v4, 28), ("Dev5Long28", v5, 28), ("Dev4Join28", v4, 28),
                            ("Dev5Join28", v5, 28), ("Dev5Final32", v5, 32)]:
        run(tag, version, n)
    for stem in ("RLong28", "RJoin28", "RFinal32"):
        lines = get(stem + "-client.txt").splitlines()
        check(lines[-1] == "PASS" and len([s for s in lines if s.startswith("capture-")]) == 10, stem + " reader")
    print("dev5 PASS")


if __name__ == "__main__":
    main()
