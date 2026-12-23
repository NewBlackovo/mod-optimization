"""Compare matched passes only. Keep late batches, including warmups, in raw files."""
from collections import defaultdict
import csv
from pathlib import Path
from statistics import median

data = Path(__file__).resolve().parents[2] / "docs/bench-data/ra-100-dev11"


def read(run):
    batches = defaultdict(dict)
    late = set()
    with (data / f"turn{run}.csv").open() as f:
        for row in csv.reader(f):
            kind, n, prefix, stride, budget, block, order, *values = row
            n, prefix, stride, budget, block, order = map(int, (n,prefix,stride,budget,block,order))
            assert n in (16,32) and prefix in (0,63,64,192) and stride in (0,64,1)
            assert budget in (8,2048) and order in (0,1)
            key = n,prefix,stride,budget,block
            if kind == "turn-late":
                assert not values and -4 <= block < 20
                late.add((key, order))
                continue
            fast, success, ticks, hz, alloc, added = values
            assert kind == "turn" and 0 <= block < 20
            assert fast == str(bool((block+order)%2)) and success == str((key,order) not in late)
            assert (int(added) > 0) == (stride != 0)
            pair = batches[key]
            assert fast not in pair
            pair[fast] = (1000*int(ticks)/int(hz), int(alloc), int(added)) if success=="True" else None
    assert len(batches)==960
    groups = defaultdict(list)
    for (n,p,s,b,i), pair in batches.items():
        off,on = pair['False'],pair['True']
        if off and on:
            assert off[2]==on[2]
            groups[n,p,s,b].append((off[0],on[0],on[1]-off[1]))
    assert len(groups)==48
    return groups


print("run peers prefix stride budget pairs off_ms on_ms median_reduction_pct wins delta_bytes")
for run in range(1,12):
    for key,pairs in sorted(read(run).items()):
        a,b,alloc = zip(*pairs)
        print(run,*key,len(pairs),round(median(a),4),round(median(b),4),
              round(100*median(1-y/x for x,y,_ in pairs),1),sum(x>y for x,y,_ in pairs),median(alloc))


def check_scope():
    import json
    import runpy
    from tempfile import TemporaryDirectory

    scope = runpy.run_path(str(Path(__file__).with_name("collection_scope.py")))
    for n in (16,32):
        path = data.parent / "ra-100-dev7-compat" / f"{n}-metrics.csv"
        assert scope["metrics"](path) == json.loads((data / f"legacy-{n}.json").read_text())["runtime"]
    with TemporaryDirectory() as directory:
        root = Path(directory)
        (root/"ids").write_text("1\n2\n")
        (root/"m").mkdir()
        (root/"m/filelist.xml").write_text('<contentpackage SteamWorkshopId="2" />')
        (root/"local").write_text('<contentpackage/>')
        config = root/"config.xml"
        config.write_text('<config><contentpackages><regularpackages><package path="m\\filelist.xml"/>'
                          '<package path="m/filelist.xml"/><package path="local"/><package path="missing"/>'
                          '</regularpackages></contentpackages></config>')
        assert scope["coverage"](config,root/"ids") == dict(reference=2,matched=1,extra=0,unresolved=1,
                                                           local=1,duplicate=1,absent_reference_ids=['1'])
        bad = root/"bad.csv"
        bad.write_text('effect_dispatch_calls,effect_dispatch_hits,effect_dispatch_fallback\n1,0,0\n1,2,0\n')
        try:
            scope["metrics"](bad)
        except ValueError:
            pass
        else:
            raise AssertionError("counter errors in adjacent windows cancelled out")


check_scope()
