"""Offline only: bound shared managed samples and compare same-window outer bridge calls."""
import csv
import hashlib
import json
import runpy
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]/'docs/bench-data/ra-100-ntcs'
# The original four exports have no common run UUID. Pin each input (LF-normalized)
# rather than accepting another 600-row timeline with the same tick numbers.
PINS = {
    'callbacks.csv': '0533d4958e43de473f51c01823637ac29a3845010011fe379e42186fedd49e1b',
    'cpu.json': 'b5607f1f5220c9dac416ac4d35c0f554ca1a22e41f7ee7e00c439e575a39527c',
    'csv': 'b996a3aeb81639a4bac7ce48c6a465cafbffc6a988a9600f8e9a2ace88f5b10a',
    'json': '26dfd679d76217e1daf6565358c4120cb3e3678660eced3efb301281bdd1009b',
}


def load(root=ROOT):
    inputs = {}
    for ext, digest in PINS.items():
        text = (root/('cpuMedA.'+ext)).read_text(encoding='ascii')
        if hashlib.sha256(text.encode('ascii')).hexdigest() != digest:
            raise ValueError('different cpuMedA input: '+ext)
        inputs[ext] = text
    return json.loads(inputs['json']), json.loads(inputs['cpu.json']), inputs['csv'], inputs['callbacks.csv']


def bounds(total, left, right):
    if any(type(n) is not int or not 0 <= n <= total for n in (total,left,right)):
        raise ValueError('invalid set counts')
    return [max(0,left+right-total), min(left,right)]


def overlap(total, counts):
    items, world, signals, lua, both, il, sl = (counts[k] for k in (
        'Item.Update','World.Step','Item.SendSignal','LuaCs','ItemsOrPhysics','ItemsWithLuaCs','SignalsWithLuaCs'))
    for a,b,intersect in ((items,world,items+world-both),(items,lua,il),(signals,lua,sl)):
        lo, hi = bounds(total,a,b)
        if type(intersect) is not int or not lo <= intersect <= hi:
            raise ValueError('impossible overlap')
    # Within LuaCs samples I∩L and S∩L are subsets of L. Nothing here
    # reveals call order or the time spent in any one method.
    return dict(item_and_world=items+world-both, item_signal_luacs_bounds=bounds(lua,il,sl),
                item_without_luacs=items-il, signal_without_luacs=signals-sl)


def analyze(report, cpu, sample, callbacks):
    if (report['arm'] != 'medical-A' or not report['core_only'] or 'ra_build' in report
            or not report['fixed_inventory'] or report['nt_banner'] != '2.1.1'
            or report['callbacks']['ntfr_202_banner'] or report['intervals'] != 600):
        raise ValueError('not the core-only RA-off medical arm')
    if ((cpu['first'],cpu['last']) != (101,500) or cpu['managed'] <= 0 or cpu['unresolved']
            or cpu['trace_events_lost'] or not 0 <= cpu['jittered'] <= 20):
        raise ValueError('wrong or incomplete CPU window')
    join = runpy.run_path(str(Path(__file__).with_name('report.py')))['join_callbacks']
    joined = join(sample,callbacks)
    if any(report['callbacks'][key] != value for key,value in joined.items()):
        raise ValueError('callback summary mismatch')
    ticks = list(csv.DictReader(sample.splitlines()))
    calls = list(csv.DictReader(callbacks.splitlines()))
    if any(int(t['frequency']) != 10**9 or int(t['elapsed']) <= 0 for t in ticks):
        raise ValueError('wrong interval clock')
    window = range(cpu['first']-1, cpu['last'])
    wall = sum(int(ticks[i]['elapsed']) for i in window)/1e6
    if cpu['csv_ms'] != round(wall,3) or abs(wall-cpu['ms']) > 1:
        raise ValueError('CPU/CSV time mismatch')

    def group(indices):
        elapsed = sum(int(ticks[i]['elapsed']) for i in indices)
        bridge = sum(int(calls[i]['duration']) for i in indices)
        return dict(n=len(indices), wall_ms=elapsed/1e6, outer_calls=sum(int(calls[i]['calls']) for i in indices),
                    ticks_with_calls=sum(int(calls[i]['calls'])>0 for i in indices),
                    bridge_ms=bridge/1e6, bridge_wall_pct=round(100*bridge/elapsed,6),
                    bridge_bytes=sum(int(calls[i]['bytes']) for i in indices))

    # Only CSVs provide individual intervals. No per-tick assignment of CPU samples.
    slow = sorted(window,key=lambda i:-int(ticks[i]['elapsed']))
    return dict(run='cpuMedA', first=101, last=500, managed=cpu['managed'], external=cpu['external'],
                managed_sets=overlap(cpu['managed'],cpu['inclusive_managed_samples']),
                window=group(window), slowest21=group(slow[:21]), slowest5=group(slow[:5]),
                slowest5_ticks=[i+1 for i in slow[:5]],
                slowest5_with_calls=[i+1 for i in slow[:5] if int(calls[i]['calls'])])


if __name__ == '__main__':
    print(json.dumps(analyze(*load()), indent=2))
