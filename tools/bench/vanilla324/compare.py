"""Summarize private 182 s dedicated-server windows, without extrapolating player capacity."""
import argparse
import csv
import math
from pathlib import Path
from statistics import mean

data = Path(__file__).resolve().parents[3] / "docs/bench-data/ra-100-324"


def read(name):
    with (data / f"{name}.csv").open() as f:
        rows = list(csv.DictReader(f))
    with (data / f"{name}-counts.csv").open() as f:
        counts = list(csv.DictReader(f))
    times = [float(r["elapsed_ms"]) for r in rows]
    assert times[0] == 0 and all(x < y for x,y in zip(times,times[1:]))
    assert 180000 < times[-1] < 182000
    assert len(counts) >= 30
    for r in counts:
        # The 5 s sample is taken before appending this tick.
        assert abs(times[int(r["n"])]-float(r["ms"])) < 0.1
    spans = sorted(y-x for x,y in zip(times,times[1:]))
    def pct(p):
        return spans[math.ceil(p*len(spans))-1]
    def rate(start,end):
        return sum(start <= t < end for t in times)*1000/(end-start)
    def bounds(k):
        v = [int(r[k]) for r in counts]
        return f"{min(v)}-{max(v)}"
    result = [name,len(rows),rate(0,182000),rate(0,60000),rate(60000,120000),rate(122000,182000),
              pct(.50),pct(.95),pct(.99),mean(float(r["work_ms"]) for r in rows),
              max(int(r["rss"]) for r in counts)/1048576]
    assert len(times) > 1000
    active = [int(r["enabled"]) for r in counts if int(r["n"])<=1000]
    result.extend([times[500]/1000, times[1000]/1000, min(active), sorted(y-x for x,y in zip(times[:1000],times[1:]))[989]])
    return result + [bounds(k) for k in ("items","chars","enabled","total","physics","world")]


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument('--nightly', action='store_true')
    args = parser.parse_args()
    groups = ("vanilla","pep","ra","lua")
    pairs = (("pep","vanilla"),("ra","vanilla"),("ra","lua"),("ra","pep"))
    if args.nightly:
        groups = ("nightly","ra","pep")
        pairs = (("nightly","pep"),("ra","nightly"),("ra","pep"))
        data = data / "nightly"
    print("group ticks tps first60 middle60 last60 interval_p50_ms p95 p99 mean_partial_ms peak_sample_rss_mib s500 s1000 min_enabled_first1000 p99_first1000 items live enabled total physics world")
    values = {}
    for name in groups:
        row = read(name)
        print(*(round(x,3) if isinstance(x,float) else x for x in row))
        values[name] = row
    for a,b in pairs:
        print(f"{a} vs {b}: TPS {100*(values[a][2]/values[b][2]-1):+.2f}%")
        if args.nightly:
            print(f"first 1000 throughput {100*(values[b][12]/values[a][12]-1):+.2f}%")
    with (data/'ra-windows.csv').open() as f:
        stable = list(csv.DictReader(f))[1:]
    for key in ("dispatch_entries","dispatch_dense","effect_frontier_hits","effect_frontier_calls",
                "effect_recipients_calls","effect_stream_calls","effect_payload_calls","effect_wheel_calls"):
        print(key,sum(int(r[key]) for r in stable))
