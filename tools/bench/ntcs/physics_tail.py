"""Recompute the archived NTCS loose-layout tails without pooling runs or dropping GC."""
import csv
import json
import runpy
from pathlib import Path
from statistics import mean

physics_summary = runpy.run_path(str(Path(__file__).with_name('report.py')))['physics_summary']
DATA = Path(__file__).resolve().parents[3]/'docs/bench-data/ra-100-ntcs'
RUNS = {'contact1A': None, 'contact1R': 'dev-1000-20', 'contact2R': 'dev-1000-20', 'contact2A': None,
        'loose6W': 'dev-1000-18', 'loose6C': 'rc-1000-2', 'loose7C': 'rc-1000-2',
        'loose8W': 'dev-1000-18', 'loose8C': 'rc-1000-3'}


def analyze(sample, observations, report, version):
    summary = physics_summary(sample, observations)
    if (summary != report['physics'] or not report['core_only'] or not report['fixed_inventory']
            or report.get('ra_build') != ('v11541-'+version if version else None)
            or report['arm'] != ('medical-R' if version else 'medical-A')
            or report['layout'] != dict(mode='loose', verified_items=4096, crates=256,
                                        loose_padding=report['added']-4352)
            or report['minimum'] != 8192 or report['maximum_items'] != 8192
            or report['settle_steps'] != 120 or 'inclusive_phases' in report):
        raise ValueError('wrong run or physics mismatch')
    ticks = list(csv.DictReader(sample.splitlines()))
    steps = list(csv.DictReader(observations.splitlines()))
    times = [int(t['elapsed']) for t in ticks]
    ordered = sorted(range(len(times)), key=lambda i: -times[i])
    if (report['p99'] != times[ordered[6]]/1e6 or report['p95'] != times[ordered[30]]/1e6
            or report['maximum'] != max(times)/1e6
            or report['gc_pause_ms'] != sum(int(t['pause_100ns']) for t in ticks)/10000
            or report['bytes_per_interval'] != round(mean(int(t['thread_bytes']) for t in ticks))):
        raise ValueError('interval mismatch')

    def window(indices):
        physics = sum(int(steps[i]['step_ns']) for i in indices)
        wall = sum(times[i] for i in indices)
        contacts = [int(steps[i]['contacts_before']) for i in indices]
        return dict(n=len(indices), contacts=[min(contacts), max(contacts)],
                    bodies=sorted({int(steps[i]['bodies']) for i in indices}),
                    physics_pct=round(100*physics/wall, 2),
                    physics_under_half=sum(2*int(steps[i]['step_ns']) < times[i] for i in indices),
                    gc_ms=sum(int(ticks[i]['pause_100ns']) for i in indices)/10000,
                    mean_ms=round(wall/len(indices)/1e6, 3),
                    outside_step_mean_ms=round((wall-physics)/len(indices)/1e6, 3),
                    mean_thread_bytes=round(mean(int(ticks[i]['thread_bytes']) for i in indices)))

    # P99 and P95 are the seventh and 31st slowest of 600. Ties: earlier tick first.
    return dict(p99_ticks=[i+1 for i in ordered[:7]], slowest7=window(ordered[:7]),
                slowest31=window(ordered[:31]), all600=window(ordered))


def archive():
    baseline = None
    for name, version in RUNS.items():
        report = json.loads((DATA/(name+'.json')).read_text())
        markers = [report[k] for k in ('medical','nt_banner','items_afflictions','warnings')]
        if baseline is None:
            baseline = markers
        if markers != baseline or any(v for k,v in report['warnings'].items() if k!='steam_unavailable'):
            raise ValueError(name+' inconsistent endpoints or warnings')
        yield name, analyze((DATA/(name+'.csv')).read_text(), (DATA/(name+'.physics.csv')).read_text(),
                            report, version)


if __name__ == '__main__':
    print(json.dumps(dict(archive()), indent=2))
