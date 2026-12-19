"""Recompute the 1.0 server table from private-loopback extracts."""
import csv
from datetime import datetime, timedelta
from pathlib import Path
from statistics import fmean, median
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parents[2] / "docs/bench-data/ra-100"
fields = "avg_update_ms p95_update_ms p99_update_ms avg_net_ms updates_per_s alloc_mb_per_s".split()


def report(tag, clients, build, profile):
    def lines(ext):
        return (root / (tag + ext)).read_text(encoding="utf-8-sig").splitlines()

    def check(condition, reason):
        if not condition:
            raise ValueError(tag + " " + reason)

    start, stop, users, length = lines("-period.txt")
    start, stop = map(datetime.fromisoformat, (start, stop))
    checks = lines("-clients.txt")
    check(int(users) == clients and int(length) == len(checks) and
          f" live={users} " in checks[-1] and all("disconnects=0 last_error=none" in s for s in checks), "connections")
    meta = lines("-build.txt")[0]
    check("v11540-" + build + "; game=1.15.40.0; role=server; profile=" + profile in meta, "version/profile")
    scene = "\n".join(lines("-scene.txt"))
    for label in ("Selected sub: Azimuth", "loose: queued 4500 ", "fire: 155/s,"):
        check(label in scene, "unexpected stress setup")
    raw = list(csv.DictReader(lines(".csv")))
    for field in ("ri_mismatch", "batch_mismatches", "es_mismatch", "lw_mismatch", "pw_limit"):
        check(not any(int(r[field]) for r in raw), field)
    if tag.startswith(("OneDev", "OneAB", "OnePair")):
        paths = lines("-paths.txt")
        for feature in ("item target plans", "power component dispatch", "crew item selection", "free island SIMD"):
            check(feature + ": installed" in paths and not any(
                value.startswith(feature + ": returning") for value in paths), feature)
    if tag.startswith("OnePair"):
        blocks = list(csv.DictReader(lines("-steps.csv")))
        check(len(blocks) == 48 * 4, "four blocks per period")
        for i, r in enumerate(blocks):
            check((int(r["period"]), int(r["block"]), r["mode"], int(r["steps"])) ==
                  (i // 4, i % 4, "ABBA"[i % 4], 12), "block order")
        for field in ("total_ms", "bytes"):
            def paired(mode):
                return [sum(float(r[field]) for r in blocks[i:i + 4] if r["mode"] == mode) / 24
                        for i in range(0, len(blocks), 4)]
            a, b = paired("A"), paired("B")
            diff = [y/x - 1 for x, y in zip(a, b)]
            print(tag, field, "A/B means", round(fmean(a), 4), round(fmean(b), 4),
                  "paired median", f"{median(diff)*100:+.2f}%", "B wins", sum(d < 0 for d in diff), "/48")
        return
    if tag.startswith("OneAB"):
        phases = list(csv.DictReader(lines("-phases.csv")))
        check("".join(p["phase"] for p in phases) == ("ABBA" if clients == 16 else "BAAB"), "sequence")
        combined = {"A": [], "B": []}
        for i, phase in enumerate(phases):
            a, b = map(datetime.fromisoformat, (phase["start"], phase["end"]))
            group = [r for r in raw if a + timedelta(seconds=float(r["wall_s"]))
                     <= datetime.fromisoformat(r["utc"]) <= b]
            check(len(group) >= 2 and all(int(r["characters"]) == clients and int(r["items"]) >= 6000
                                         for r in group), "phase windows")
            combined[phase["phase"]].extend(group)
            print(tag, i+1, phase["phase"], len(group), *(f"{fmean(float(r[k]) for r in group):.4f}" for k in fields))
        for mode, group in combined.items():
            print(tag, mode, len(group), *(f"{fmean(float(r[k]) for r in group):.4f}" for k in fields))
        return
    sample = [r for r in raw if start + timedelta(seconds=10 + float(r["wall_s"]))
              <= datetime.fromisoformat(r["utc"]) <= stop]
    check(len(sample) >= 3 and all(r["profile"] == profile and int(r["characters"]) == clients and
                                  int(r["items"]) >= 6000 for r in sample), "steady windows")
    alerts = root / (tag + "-warnings.csv")
    warnings = len(lines("-warnings.csv")) - 1 if alerts.is_file() else 0
    print(tag, len(sample), *(f"{fmean(float(r[k]) for r in sample):.4f}" for k in fields), warnings)


def micro():
    records = list(csv.DictReader((root / "geometry.csv").read_text(encoding="utf-8-sig").splitlines()))
    for label in sorted(set(r["test"] for r in records)):
        group = [r for r in records if r["test"] == label]
        if len(group) != 24:
            raise ValueError(label)
        a, b = (median(float(r[k]) for r in group) for k in ("vanilla_us", "mod_us"))
        print(label, f"{a:.3f} -> {b:.3f} us ({(b/a - 1)*100:+.1f}%)")
    for index in range(1, 4):
        lines = (root / f"light-{index}.txt").read_text().splitlines()
        for label in ("dense", "static", "moving"):
            a, b = (median(float(s.split(",")[3]) for s in lines if s.startswith(label + "," + variant + ","))
                    for variant in ("vanilla", "RA"))
            print("light", index, label, f"{a:.3f} -> {b:.3f} us ({(b/a-1)*100:+.1f}%)")


if __name__ == "__main__":
    print("run windows", *fields, "packet_warnings")
    for n in (16, 32):
        for prefix, build, profile in (("OnebaseMix", "rc-0516-4", "baseline"),
                                       ("OneOldR", "rc-0516-4", "optimized"),
                                       ("OneDevR", "dev-1000-1", "optimized")):
            name = prefix + str(n)
            report(name, n, build, profile)
    for n in (16, 32):
        report(f"OneAB{n}", n, "dev-1000-1", "optimized")
    for n in (16, 32):
        report(f"OnePair{n}", n, "dev-1000-1", "optimized")
    proof = (root / "OneTsm1-paths.txt").read_text(encoding="utf-8")
    clients = (root / "OneTsm1-clients.txt").read_text(encoding="utf-8").splitlines()
    if ("ContentPackage T.S.M" not in proof or "LocalMods/TSM/Lua/Autorun/" not in proof or
            "using compatibility paths" not in proof or " live=3 " not in clients[-1] or
            any("disconnects=0 last_error=none" not in line for line in clients)):
        raise ValueError("T.S.M load or client check")
    print("T.S.M scripts, network compatibility and 3 protocol clients confirmed")
    micro()
