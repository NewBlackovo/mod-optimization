"""Recompute dev7 compatibility counters and dev8 isolated packet medians."""
import csv
import json
import runpy
from pathlib import Path
from statistics import median

root = Path(__file__).resolve().parents[2]
data = root / 'docs/bench-data/ra-100-dev8'
bracket = runpy.run_path(str(root / 'tools/bench/linux_peak.py'))['bracket']


def counters(n):
    with (data.parent / 'ra-100-dev7-compat' / f'{n}-metrics.csv').open() as f:
        rows = list(csv.DictReader(f))
    for feature in ('wheel', 'stream', 'payload'):
        calls, hits, fallback = (sum(int(r[f'effect_{feature}_{key}']) for r in rows)
                                 for key in ('calls', 'hits', 'fallback'))
        assert calls == hits + fallback
        print(n, feature, calls, hits, fallback)


def packets(version):
    with (data / f'{version}-wire.csv').open() as f:
        rows = list(csv.DictReader(f))
    assert len(rows) == 3000
    print('version peers events median_us_per_batch_A_B_C bytes_per_batch_A_B_C')
    for n in (16, 32):
        for size in (2, 8, 32, 96, 128):
            group = [r for r in rows if int(r['peers']) == n and int(r['events']) == size]
            assert len({(r['packet_bytes'], r['sent']) for r in group}) == 1
            times, alloc = [], []
            for mode in 'ABC':
                selected = [r for r in group if r['mode'] == mode]
                assert sorted(int(r['block']) for r in selected) == sorted(list(range(50))*2)
                times.append(round(median(1e6*int(r['ticks'])/int(r['frequency'])/int(r['rounds'])
                                          for r in selected), 2))
                alloc.append(median(int(r['allocated'])/int(r['rounds']) for r in selected))
            print(version, n, size, times, alloc)


def alignment():
    samples = [json.loads(line) for line in (data / 'linux-probe.jsonl').read_text().splitlines()]
    assert all('VmRSS_KiB' in s for s in samples)
    test = [{'np_end_unix_ms': samples[8]['utc_ms'], 'np_ms': 1500}]
    hit, = bracket(samples, test)
    assert hit['samples'] and hit['samples'][0]['read_end_ms'] <= hit['end_ms'] - 1500
    gap, = bracket(samples[:3]+samples[8:], test)
    assert gap['samples'] is None
    assert list(bracket(samples, [{}])) == []
    try:
        list(bracket(samples[::-1], test))
    except ValueError:
        pass
    else:
        raise AssertionError('clock reversal accepted')
    print('Linux probe alignment, gap, old schema, reversal OK (synthetic frame)')


if __name__ == '__main__':
    alignment()
    for clients in (16, 32):
        counters(clients)
    for version in (40, 41):
        packets(version)
