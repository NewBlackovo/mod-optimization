"""Keep failed samples. Compare only complete alternating pairs, not partial work."""
import csv
from pathlib import Path
from statistics import median

data = Path(__file__).resolve().parents[2] / 'docs/bench-data/ra-100-dev10'
print('run peers prefix pairs fallback_off/on median_ms_off/on median_paired_reduction_pct wins')
for run in (1, 2, 3):
    rows = {}
    with (data / f'queue-{run}.csv').open() as f:
        for row in csv.DictReader(f):
            n, prefix, block, order = map(int, (row[k] for k in ('peers','prefix','block','order')))
            assert row['enabled'] == str((block + order) % 2 == 1)
            assert row['status'] in ('livequeue','livefallback')
            key = n, prefix, block, int(row['enabled']=='True')
            assert key not in rows
            if row['status']=='livequeue':
                assert (int(row['direct'])>0) == (key[-1] and prefix<64)
                rows[key] = 1000*int(row['ticks'])/int(row['frequency'])
            else:
                rows[key] = None
    for n in (16,32):
        for prefix in (0,1,63,64):
            pairs = [(rows[n,prefix,b,0],rows[n,prefix,b,1]) for b in range(24)]
            good = [(a,b) for a,b in pairs if a and b]
            off,on = zip(*good)
            print(run,n,prefix,len(good),[v.count(None) for v in zip(*pairs)],
                  [round(median(v),3) for v in (off,on)],
                  round(100*median(1-b/a for a,b in good),1),sum(a>b for a,b in good))
