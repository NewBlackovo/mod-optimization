"""Extract numeric samples and allowlisted test markers from isolated local runs."""
import csv
from pathlib import Path
import shutil
import argparse

data = Path(__file__).resolve().parents[3] / 'docs/bench-data/ra-100-324'
markers = ('INITIAL items=', 'CREW items=', 'REQUESTED items=', 'READY items=', 'END items=',
           'EP_AUDIT_', 'Barotrauma Dedicated Server ', '  Level seed:', '  Submarine:',
           '  Game mode:', '[ReboundGuard] loaded;',
           '[LuaCsForBarotraumaPluginServer] LuaCsForBarotrauma loaded')


def export(name, stem, data):
    log = Path(stem+'.log').read_text(errors='replace').splitlines()
    assert any('EP_AUDIT_FINISHED' in line for line in log)
    assert any(line.startswith('READY items=5680 chars=324 physics=15615 ') for line in log)
    assert any(line.startswith('[ReboundGuard] loaded;') for line in log) == (name == 'ra')
    assert any('LuaCs running state entered' in line for line in log) == (name in ('ra','lua'))
    shutil.copyfile(stem+'.csv', data/(name+'.csv'))
    with (data/(name+'-counts.csv')).open('w') as f:
        writer = csv.DictWriter(f, 'ms n items chars physics world enabled total rss'.split(), lineterminator='\n')
        writer.writeheader()
        for line in log:
            if line.startswith('SAMPLE ms=') and not line.startswith('SAMPLE ms=-'):
                writer.writerow(dict(kv.split('=') for kv in line.split()[1:]))
    with (data/(name+'-info.txt')).open('w') as f:
        for line in log:
            if line.startswith(markers):
                print(line.split('; metrics_csv=')[0].strip(), file=f)
    if name == 'ra':
        # A reused server directory may contain other sessions.
        loaded, = [line for line in log if line.startswith('[ReboundGuard] loaded;')]
        report = Path(loaded.split('; metrics_csv=')[1].split(';')[0]).name
        assert report.endswith('_metrics.csv')
        src = Path('ra/ReboundGuardReports') / report
        with src.open() as f, (data/'ra-windows.csv').open('w') as out:
            rows = csv.DictReader(f)
            keys = [k for k in rows.fieldnames if k.startswith(('effect_', 'dispatch_')) or k in
                    ('wall_s','items','characters','physics_bodies','avg_update_ms','avg_net_ms',
                     'gc_pause_ms','alloc_mb_per_s','working_set_mb','max_update_ms')]
            writer = csv.DictWriter(out, keys, extrasaction='ignore', lineterminator='\n')
            writer.writeheader()
            for row in rows:
                if row['items'] != 'items':
                    writer.writerow(row)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--nightly', action='store_true')
    parser.add_argument('groups', nargs='*')
    args = parser.parse_args()
    groups = ('nightly','ra','pep') if args.nightly else ('vanilla','pep','ra','lua')
    if args.nightly:
        data = data / 'nightly'
        data.mkdir(exist_ok=True)
    for variant in args.groups or groups:
        if variant not in groups:
            raise ValueError(variant)
        export(variant, 'ab-'+variant if args.nightly else variant+'-41', data)
