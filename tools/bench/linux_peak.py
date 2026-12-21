"""Sample one Linux process externally, then bracket RA peak frames on the same host."""
import argparse
import csv
import json
import time
from bisect import bisect_left, bisect_right
from pathlib import Path


def identity(proc):
    # /proc/pid/stat field 22. The command name may contain spaces and ')'.
    return (proc / 'stat').read_text().rsplit(')', 1)[1].split()[19]


def group(proc):
    for line in (proc / 'cgroup').read_text().splitlines():
        if line.startswith('0::/'):
            path = Path(line[4:])
            if '..' not in path.parts:
                root = Path('/sys/fs/cgroup') / path
                if proc.name in (root / 'cgroup.procs').read_text().split():
                    return root
    return None


def sample(proc):
    start = time.time_ns() // 1000000
    status = (proc / 'status').read_text().splitlines()
    row = {'utc_ms': start}
    for line in status:
        key, _, value = line.partition(':')
        if key in ('VmRSS', 'VmSwap'):
            row[key + '_KiB'] = int(value.split()[0])
    try:
        root = group(proc)
        if root:
            values = {}
            for name in ('memory.current', 'memory.max', 'memory.swap.current', 'memory.swap.max'):
                file = root / name
                if file.exists():
                    values[name] = file.read_text().strip()
            for name, keys in [('memory.events', ('high', 'max', 'oom', 'oom_kill')),
                               ('cpu.stat', ('nr_throttled', 'throttled_usec'))]:
                for line in (root / name).read_text().splitlines():
                    key, value = line.split()
                    if key in keys:
                        values[name + '.' + key] = int(value)
            if group(proc) == root:
                row.update(values)
    except OSError:
        pass  # Never substitute host totals for unavailable container data.
    row['read_end_ms'] = time.time_ns() // 1000000
    return row


def collect(pid, seconds):
    proc = Path('/proc') / str(pid)
    token = identity(proc)
    until = time.monotonic() + seconds
    while time.monotonic() < until:
        try:
            row = sample(proc)
            if identity(proc) != token:
                break
        except (FileNotFoundError, ProcessLookupError):
            break
        print(json.dumps(row), flush=True)
        time.sleep(.25)


def bracket(samples, rows):
    starts = [s['utc_ms'] for s in samples]
    ends = [s['read_end_ms'] for s in samples]
    if any(a > b for a, b in zip(starts, ends)) or any(a >= b for a, b in zip(ends, starts[1:])):
        raise ValueError('clock reversal or overlapping samples')
    for row in rows:
        if row.get('np_end_unix_ms', '') in ('', '-1'):
            continue
        end = int(row['np_end_unix_ms'])
        start = end - float(row['np_ms'])
        i = bisect_right(ends, start) - 1
        j = bisect_left(starts, end)
        result = {'end_ms': end, 'duration_ms': float(row['np_ms']), 'samples': None}
        if i >= 0 and j < len(samples) and all(starts[k+1]-starts[k] <= 750 for k in range(i,j)):
            result['samples'] = samples[i:j+1]
        yield result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='action', required=True)
    record = commands.add_parser('record')
    record.add_argument('pid', type=int)
    record.add_argument('seconds', type=int)
    join = commands.add_parser('join')
    join.add_argument('samples', type=Path)
    join.add_argument('metrics', type=Path)
    args = parser.parse_args()
    if args.action == 'record':
        if not 1 <= args.seconds <= 86400 or args.pid <= 0:
            parser.error('positive PID and 1..86400 seconds required')
        collect(args.pid, args.seconds)
    else:
        samples = [json.loads(line) for line in args.samples.read_text().splitlines()]
        found = False
        with args.metrics.open(encoding='utf-8-sig', newline='') as f:
            # MetricsCsv may repeat the header with a changed column set.
            def rows():
                fields = None
                for line in csv.reader(f):
                    if line and line[0] == 'utc':
                        fields = line
                    elif fields and len(line) == len(fields):
                        yield dict(zip(fields, line))
            for result in bracket(samples, rows()):
                print(json.dumps(result))
                found = True
        if not found:
            parser.error('no timed peaks (requires dev8 network diagnostics)')


if __name__ == '__main__':
    main()
