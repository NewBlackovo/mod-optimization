"""Extract numeric samples and allowlisted test markers from the four local runs."""
import csv
from pathlib import Path
import shutil
import sys

data = Path(__file__).resolve().parents[3] / 'docs/bench-data/ra-100-324'
markers = ('INITIAL items=', 'CREW items=', 'REQUESTED items=', 'READY items=', 'END items=',
           'EP_AUDIT_', 'Barotrauma Dedicated Server ', '  Level seed:', '  Submarine:',
           '  Game mode:', '[ReboundGuard] loaded;',
           '[LuaCsForBarotraumaPluginServer] LuaCsForBarotrauma loaded')


def export(name):
    log = Path(name+'-41.log').read_text(errors='replace').splitlines()
    assert any('EP_AUDIT_FINISHED' in line for line in log)
    assert any(line.startswith('READY items=5680 chars=324 physics=15615 ') for line in log)
    assert any(line.startswith('[ReboundGuard] loaded;') for line in log) == (name == 'ra')
    assert any('LuaCs running state entered' in line for line in log) == (name in ('ra','lua'))
    shutil.copyfile(name+'-41.csv', data/(name+'.csv'))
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
        src, = Path('ra/ReboundGuardReports').glob('*metrics.csv')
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
    for variant in sys.argv[1:] or ('vanilla','pep','ra','lua'):
        if variant not in ('vanilla','pep','ra','lua'):
            raise ValueError(variant)
        export(variant)
