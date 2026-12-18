"""Validate 0.5.16 captures. Separate burst, steady and double-evaluation trials."""
import csv
import sys
from datetime import datetime, timedelta
from pathlib import Path
from statistics import fmean

root = Path(__file__).resolve().parents[2] / "docs/bench-data/ra-0516"
tags = ("Baseline16Loose32", "Base16Mix16", "Base16Fire32", "Fix16Loose32",
        "Fix16Fire32", "Fix16Mix16", "Final16Loose32", "Verify16Mixed32", "Release16Loose32", "Verify16RC4Mix32")


def run(tag):
    def lines(suffix):
        return (root / (tag + suffix)).read_text(encoding="utf-8-sig").splitlines()

    def check(condition, message):
        if not condition:
            raise ValueError(tag + " " + message)

    build = ("dev-0515-5" if tag.startswith("Base") else
             "rc-0516-4" if tag == "Verify16RC4Mix32" else
             "rc-0516-3" if tag == "Release16Loose32" else
             "rc-0516-1" if tag in ("Fix16Loose32", "Fix16Fire32") else "rc-0516-2")
    check("v11540-" + build + "; game=1.15.40.0;" in lines("-build.txt")[0], "build")
    start, stop, n, count = lines("-period.txt")
    start, stop = map(datetime.fromisoformat, (start, stop))
    clients = lines("-clients.txt")
    check(len(clients) == int(count) and int(n) == (16 if tag.endswith("Mix16") else 32)
          and f" live={n} " in clients[-1]
          and all("disconnects=0 last_error=none" in r for r in clients), "clients")
    scene = " ".join(lines("-scene.txt"))
    for key, text in (("Loose", "loose: queued 8000 "), ("Mix", "loose: queued 4500 "),
                      ("Mix", "fire: 155/s,"), ("Fire", "fire: 220/s,")):
        if key in tag:
            check(text in scene, "load")
    rows = list(csv.DictReader(lines(".csv")))

    def total(k, group=rows):
        return sum(int(r.get(k, 0)) for r in group)

    for k in ("ri_mismatch", "batch_mismatches", "es_mismatch", "lw_mismatch", "pw_limit"):
        if tag == "Verify16Mixed32" and k == "ri_mismatch":
            check(total(k) == 1, "missing archived RC2 failure")
            print(tag, "REJECTED RC2 position mismatch", total(k))
        else:
            check(total(k) == 0, k)
    check(total("pw_passes") > 0, "scheduler inactive")
    verified = [total(k) for k in ("ri_checked", "batch_checked", "es_checked", "lw_checked")]
    if tag.startswith("Verify"):
        check(verified[0] and verified[2] and total("ev_views") and total("pq_skipped") and
              not total("pw_refused"), "insufficient coverage")
        print(tag, "ri/batch/es/lw", *verified, "views", total("ev_views"),
              "pending", total("pq_skipped"), "mismatch", total("ri_mismatch"),
              "late", total("ri_late"), "direct", total("ri_direct"))
        if tag == "Verify16RC4Mix32":
            check(total("ri_direct") > 0, "direct FIFO not exercised")
        return
    check(not any(verified), "timing contaminated by verification")

    def report(label, group):
        check(len(group) >= 2, label)
        values = [f"{fmean(float(r[k]) for r in group):.4f}" for k in
                  ("avg_net_ms", "p99_net_ms", "avg_update_ms", "updates_per_s", "alloc_mb_per_s")]
        counters = [total(k, group) for k in ("ri_fallback", "batch_visited", "pq_skipped", "ri_expired",
                                              "ev_views", "ev_saved", "es_single", "ri_direct")]
        print(tag, build, label, len(group), *values, *counters)

    if "Loose" in tag:
        report("burst", [r for r in rows if int(r["items"]) >= 10000 and
                         datetime.fromisoformat(r["utc"]) <= stop][:2])
    report("steady", [r for r in rows if start + timedelta(seconds=10+float(r["wall_s"]))
                      <= datetime.fromisoformat(r["utc"]) <= stop])


if __name__ == "__main__":
    print("trial build group windows meanNet p99Net simMs updates/s MiB/s fallback visits pending renew views saved single direct")
    for name in sys.argv[1:] or tags:
        if name not in tags:
            raise ValueError(name)
        run(name)
