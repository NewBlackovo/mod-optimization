"""Read enabled Barotrauma packages locally. Never export names, paths or config values."""
import argparse
import csv
import json
from pathlib import Path
from xml.etree import ElementTree as ET

reference = Path(__file__).resolve().parents[2] / "docs/bench-data/ra-100-dev11/3552504014.ids"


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
    for key in ("np_ms", "event_index_max_unique", "working_set_mb"):
        values = [float(r[key]) for r in rows if r.get(key) and float(r[key]) >= 0]
        if values:
            result[key] = dict(first=values[0], peak=max(values), last=values[-1])
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--config", type=Path)
    parser.add_argument("--metrics", type=Path)
    parser.add_argument("--ids", type=Path, default=reference)
    args = parser.parse_args()
    if not (args.metrics or args.config):
        parser.error("provide --metrics or --config")
    report = {}
    if args.config:
        report["configured"] = coverage(args.config, args.ids)
    if args.metrics:
        report["runtime"] = metrics(args.metrics)
    print(json.dumps(report, allow_nan=False))
