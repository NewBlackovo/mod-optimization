"""Check packaged sources and synthetic server evidence with Python 3.11+."""
import csv
from datetime import datetime, timedelta
from hashlib import sha256
from pathlib import Path
from statistics import median
from zipfile import ZipFile

REPO = Path(__file__).resolve().parents[2]
DATA = REPO / "docs/bench-data/ra-100-dev4"


def check(ok, why):
    if not ok:
        raise ValueError(why)


def source(version):
    digest = sha256()
    with ZipFile(REPO / f"release/RuntimeAccelerator-1.0.0-dev{version}.zip") as archive:
        check(archive.testzip() is None, "archive CRC")
        contents = {name.split("/", 1)[1]: archive.read(name) for name in archive.namelist()}
    if version == 4:
        check(sha256((REPO / "release/RuntimeAccelerator-1.0.0-dev4.zip").read_bytes()).hexdigest() ==
              "1ccfe41d01df4ed1a429a062819a1eecc06221c80b2e6d0954cdfd3ae5675a43", "dev4 release changed")
    compare_tree = version == 4 and 'BuildLabel = "v11540-dev-1000-4"' in (
        REPO / "ReboundGuard/CSharp/Shared/Plugin.cs").read_text(encoding="utf-8-sig")
    for path, buf in sorted(contents.items(), key=lambda i: i[0].lower()):
        if not path.startswith("CSharp/") or not path.endswith(".cs"):
            continue
        normalized = buf.replace(b"\r\n", b"\n")
        if compare_tree:
            check(normalized == (REPO / "ReboundGuard" / path).read_bytes().replace(b"\r\n", b"\n"),
                  f"source drift since dev4 in {path}")
        digest.update(path.removeprefix("CSharp/").encode() + b"\0")
        digest.update(sha256(normalized).digest())
    return digest.hexdigest(), set(contents)


def collect(tag, digest):
    text = (DATA / (tag + "-summary.txt")).read_text(encoding="utf8")
    check(text.splitlines()[0].split()[-1] == digest, tag + " source")
    with (DATA / (tag + ".csv")).open(encoding="utf-8-sig", newline="") as f:
        rows = [row for row in csv.DictReader(f) if row["utc"] != "utc"]
    check(len(rows) >= 4, tag + " missing windows")
    check(all(float(row[k]) == 0 for row in rows for k in row
              if "mismatch" in k or k.endswith("_failed")), tag + " divergent decisions")
    def count(key):
        return int(sum(float(r[key]) for r in rows))
    check(count("ri_checked") and count("lw_checked") and count("es_checked"), tag + " missing verification")
    if tag.startswith("Dev4"):
        check(all(row["np_mask"] == "2047" and float(row["np_ms"]) == float(row["max_net_ms"])
                  for row in rows), tag + " peak mismatch")
        check(count("effect_components_hits") > 0, tag + " inactive component lookup")
        check(0 < count("ev_reused_views") <= count("ev_verified_views") ==
              count("effect_liveview_hits") == count("effect_liveview_calls"), tag + " live view")
        check(count("effect_wheel_hits") == 0 and count("effect_recipients_hits") > 0,
              tag + " script compatibility")
    if tag == "Dev4Release":
        check(count("effect_history_hits") == 511 and "history=6506 " in text and "history=12713 " in text,
              "two late joins")
        return
    bounds = (DATA / (tag + "-period.txt")).read_text().splitlines()
    start, end = map(datetime.fromisoformat, bounds[:2])
    check(bounds[2] == "28" and "ingame=28 " in text and "live=28 " in text, tag + " clients")
    valid = []
    for row in rows:
        stamp = datetime.fromisoformat(row["utc"])
        if start <= stamp - timedelta(seconds=float(row["wall_s"])) and stamp <= end:
            valid.append({k:float(v) for k,v in row.items() if k in
                          ("wall_s","updates_per_s","avg_update_ms","net_ms_per_s","alloc_mb_per_s",
                           "p99_net_ms","max_net_ms","max_update_ms")})
    check(len(valid) >= 3, tag + " partial workload")
    return valid


def report(tag, rows):
    wall = sum(r["wall_s"] for r in rows)
    def rate(key):
        return sum(r[key] * r["wall_s"] for r in rows) / wall
    sim = sum(r["avg_update_ms"] * r["updates_per_s"] * r["wall_s"] for r in rows) / wall
    print(f"{tag}: n={len(rows)} seconds={wall:.2f} TPS={rate('updates_per_s'):.3f} "
          f"sim={sim:.3f} net={rate('net_ms_per_s'):.3f} alloc={rate('alloc_mb_per_s'):.3f} "
          f"p99_net_median={median(r['p99_net_ms'] for r in rows):.3f} "
          f"peak_net={max(r['max_net_ms'] for r in rows):.3f} peak_sim={max(r['max_update_ms'] for r in rows):.3f}")


def main():
    old, old_files = source(3)
    new, new_files = source(4)
    check(old_files <= new_files, "removed package paths")
    collect("Dev4Release", new)
    for version, digest in [(3,old),(4,new)]:
        combined = []
        for suffix in ["", "R"]:
            tag = f"Dev{version}P28{suffix}"
            rows = collect(tag, digest)
            report(tag, rows)
            combined.extend(rows)
        report(f"dev{version}", combined)
    print("First pass 4/3, second pass 3/4. Only complete timed windows.")


if __name__ == "__main__":
    main()
