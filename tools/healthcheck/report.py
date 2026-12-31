"""Recompute only the two dev21 synthetic limb selection micro-tests; never a server score."""
import json
from pathlib import Path
from statistics import median

DATA = Path(__file__).resolve().parents[2] / 'docs/bench-data/ra-100-ntcs'
ORDERS = ('ABBABAAB', 'BAABABBA')


def summarize(data, order):
    expected = dict(runtime='8.0.18', methods=14, edgeCounts=[3,2,3,3], exceptional=4,
                    counts=[1672,419,279,1726], seed=11541, inputs=4096, passes=32,
                    warmup=16, order=order)
    if order not in ORDERS or any(data.get(k) != v for k,v in expected.items()):
        raise ValueError('unexpected target, input mix or differential coverage')
    rows = data['windows']
    if len(rows) != 16 or ''.join(row['arm'] for row in rows) != order*2:
        raise ValueError('wrong window order')
    calls = data['passes'] * data['inputs']
    for row in rows:
        if (any(type(row[k]) is not int or row[k] < 0 for k in ('ns','bytes','gc0','gc1','gc2'))
                or not row['ns'] or not row['gc2'] <= row['gc1'] <= row['gc0']):
            raise ValueError('invalid measurement')
    result = {}
    for arm in 'AB':
        subset = [r for r in rows if r['arm'] == arm]
        costs = [r['ns']/calls for r in subset]
        result[arm] = dict(ns_per_call_min_median_max=[round(f(costs),3) for f in (min,median,max)],
                           bytes_per_window=sorted({r['bytes'] for r in subset}),
                           bytes_per_call_median=median(r['bytes'] for r in subset)/calls,
                           collections=[sum(r[k] for r in subset) for k in ('gc0','gc1','gc2')])
    pairs = [{r['arm']: r['ns'] for r in rows[i:i+2]} for i in range(0,16,2)]
    savings = [100*(1-p['B']/p['A']) for p in pairs]
    result['adjacent_pair_reduction_pct_min_median_max'] = [round(f(savings),2) for f in (min,median,max)]
    return result


if __name__ == '__main__':
    for order in ORDERS:
        data = json.loads((DATA / ('dev21-limb-'+order+'.json')).read_text(encoding='ascii'))
        print(order, json.dumps(summarize(data, order)))
