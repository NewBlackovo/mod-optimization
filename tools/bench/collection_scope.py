"""Read enabled Barotrauma packages locally. Never export names, paths or config values."""
import argparse
import csv
import json
from pathlib import Path
from xml.etree import ElementTree as ET

reference = Path(__file__).resolve().parents[2] / "docs/bench-data/ra-100-dev11/3552504014.ids"


def inventory(roots, manifest=reference):
    """Compare public package metadata across local caches without loading any package."""
    ids = manifest.read_text(encoding="utf-8-sig").split()
    if not ids or len(set(ids)) != len(ids) or not all(i.isascii() and i.isdecimal() for i in ids):
        raise ValueError("expected unique decimal collection IDs")
    roots = [Path(d).resolve(strict=True) for d in roots]
    if not roots or len(set(roots)) != len(roots) or not all(d.is_dir() for d in roots):
        raise ValueError("supply distinct cache directories")
    counts = dict(reference=len(ids), caches=len(roots), valid_by_cache=[0]*len(roots),
                  invalid_files=0, mismatched_ids=0, present=0, absent=0, multiple=0,
                  missing_version=0, missing_hash=0, version_conflict=0, hash_conflict=0,
                  different_metadata=0, identical_complete=0)
    for key in ids:
        copies = []
        for index, root in enumerate(roots):
            try:
                path = root / key / "filelist.xml"
                if not path.is_file():
                    continue
                attrs = {k.lower():v.strip() for k,v in ET.parse(path).getroot().attrib.items()}
            except (ET.ParseError, OSError, ValueError):
                counts["invalid_files"] += 1
                continue
            if attrs.get("steamworkshopid") != key:
                counts["mismatched_ids"] += 1
                continue
            counts["valid_by_cache"][index] += 1
            copies.append((attrs.get("modversion",""),attrs.get("expectedhash","").upper()))
        counts["present" if copies else "absent"] += 1
        if not copies:
            continue
        for label, values in zip(("version","hash"),zip(*copies)):
            counts["missing_"+label] += "" in values
            counts[label+"_conflict"] += len(set(values)-{""}) > 1
        if len(copies) > 1:
            counts["multiple"] += 1
            counts["different_metadata"] += len(set(copies)) > 1
            counts["identical_complete"] += len(set(copies)) == 1 and all(copies[0])
    return counts


def coverage(config, manifest=reference):
    ids = set(manifest.read_text().split())
    if not ids or not all(i.isdecimal() for i in ids):
        raise ValueError("invalid collection IDs")
    packages = ET.parse(config).find(".//regularpackages")
    if packages is None:
        raise ValueError("missing regularpackages")
    enabled = set()
    missing = local = duplicate = 0
    for entry in packages.findall("package"):
        path = config.parent / entry.get("path", "").replace("\\", "/")
        try:
            attrs = {k.lower(): v for k, v in ET.parse(path).getroot().attrib.items()}
        except (OSError, ET.ParseError):
            missing += 1
            continue
        key = attrs.get("steamworkshopid", "")
        if not key.isdecimal() or int(key) == 0:
            local += 1
        elif key in enabled:
            duplicate += 1
        else:
            enabled.add(key)
    return dict(reference=len(ids), matched=len(ids & enabled), extra=len(enabled-ids),
                unresolved=missing, local=local, duplicate=duplicate,
                absent_reference_ids=sorted(ids-enabled, key=int))


def metrics(path):
    with path.open(encoding="utf-8-sig") as f:
        rows = list(csv.DictReader(f))
    if not rows:
        raise ValueError("empty metrics")
    result = dict(windows=len(rows))
    for name in ("dispatch", "components", "recipients", "wheel", "stream", "payload", "history", "removal"):
        keys = ["effect_"+name+"_"+key for key in ("calls", "hits", "fallback")]
        if not all(row.get(k) for row in rows for k in keys):
            continue
        totals = dict(calls=0, hits=0, fallback=0)
        for row in rows:
            calls, hits, fallback = (int(row[k]) for k in keys)
            if calls != hits + fallback or min(hits, fallback) < 0:
                raise ValueError("inconsistent counters for "+name)
            totals["calls"] += calls
            totals["hits"] += hits
            totals["fallback"] += fallback
        for field in ("on", "installed", "failed"):
            key = "effect_"+name+"_"+field
            if all(r.get(key) in ("0", "1") for r in rows):
                totals[field+"_windows"] = sum(int(r[key]) for r in rows)
        result[name] = totals
    for key in ("ri_direct", "ri_late", "ri_mismatch", "ri_live_passes", "dispatch_entries",
                "dispatch_profiling", "dispatch_small", "dispatch_dense", "dispatch_blocked"):
        if all(r.get(key) for r in rows):
            result[key] = sum(int(r[key]) for r in rows)
    depths = ("empty", "short", "warm", "long")
    columns = {prefix + d for prefix in ("ri_fifo_", "ri_future_") for d in depths}
    if columns.intersection(rows[0]):
        if not columns.issubset(rows[0]):
            raise ValueError("incomplete live queue columns")
        result["live_queue"] = {}
        for depth in depths:
            accepted = future = 0
            for row in rows:
                a, f = row["ri_fifo_"+depth], row["ri_future_"+depth]
                if not (a and f and a.isdecimal() and f.isdecimal() and int(f) <= int(a)):
                    raise ValueError("invalid live queue window")
                accepted += int(a)
                future += int(f)
            result["live_queue"][depth] = dict(accepted=accepted, future=future,
                future_pct=100*future/accepted if accepted else None)
    for key in ("np_ms", "event_index_max_unique", "working_set_mb"):
        values = [float(r[key]) for r in rows if r.get(key) and float(r[key]) >= 0]
        if values:
            result[key] = dict(first=values[0], peak=max(values), last=values[-1])
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--config", type=Path)
    parser.add_argument("--cache", type=Path, action="append", help="root containing numeric workshop subdirectories, repeatable")
    parser.add_argument("--metrics", type=Path)
    parser.add_argument("--ids", type=Path, default=reference)
    args = parser.parse_args()
    if not (args.metrics or args.config or args.cache):
        parser.error("provide --metrics, --config or --cache")
    report = {}
    if args.cache:
        report["inventory"] = inventory(args.cache, args.ids)
    if args.config:
        report["configured"] = coverage(args.config, args.ids)
    if args.metrics:
        report["runtime"] = metrics(args.metrics)
    print(json.dumps(report, allow_nan=False))
