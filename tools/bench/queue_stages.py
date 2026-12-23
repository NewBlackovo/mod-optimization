"""Check RA_QUEUE_STAGES=1 offline captures. Never export full process logs."""
import argparse
import csv
import gzip
import re
from pathlib import Path
from statistics import median

DATA = Path(__file__).resolve().parents[2]/"docs/bench-data/ra-100-dev15/queue"
HEADER = ("stage peers prefix recent block verify slot inject filter_us gap_us "
          "verify_us after_us total_us gc_us accepted late bad unchanged").split()


def require(value, why):
    if not value:
        raise ValueError(why)


def check(text):
    raw = text.splitlines()
    require(raw and raw[0] == ",".join(HEADER) and all(
        re.fullmatch(r"stage(?:,-?[0-9]+){17}", line) for line in raw[1:]), "invalid stage data")
    table = csv.DictReader(raw)
    require(table.fieldnames == HEADER, "unexpected header")
    expected = {(n,p,r,b,v,j) for n in (16,32) for p in (0,64) for r in (0,1)
                for b in range(-1,8) for v in (0,1) for j in range(n)}
    rows = []
    for record in table:
        require(record.pop("stage") == "stage" and None not in record, "invalid row")
        row = {k:int(x) for k,x in record.items()}
        key = tuple(row[k] for k in HEADER[1:7])
        require(key in expected, "duplicate or invalid sample")
        expected.remove(key)
        n,p,r,b,v,j = key
        pause = (1+v) if b == -1 and j == 1 else 0
        require(row["inject"] == pause and row["bad"] == 0, "control mismatch")
        require(all(row[k]>=0 for k in HEADER[8:14]), "negative duration")
        require(v or row["verify_us"] == row["gap_us"] == 0, "unexpected verification")
        require(sum(row[k] for k in HEADER[8:12]) <= row["total_us"]+2, "clock order")
        if pause:
            require(row["filter_us" if pause==1 else "verify_us"]>=12000, "missing delay")
        result = (row["accepted"], row["late"], row["unchanged"])
        require(result == (0,1,1) or (not pause and result == (1,0,-1)), "unsafe fallback")
        rows.append(row)
    require(not expected, "incomplete run")
    return rows


def report(rows):
    delayed = [r for r in rows if r["inject"]]
    print("attempts",len(rows),"injected",len(delayed),
          "natural rejections incl warmup",sum(r["late"] for r in rows)-len(delayed))
    for v in (0,1):
        measured = [r for r in rows if r["block"]>=0 and r["verify"]==v]
        for k in ("filter_us","verify_us","total_us"):
            values = sorted(r[k] for r in measured)
            print("verify",v,"n",len(values),k,"median/p99/max",
                  median(values),values[(len(values)*99-1)//100],values[-1])
    for recent in (0,1):
        for verify in (0,1):
            group = [r for r in rows if r["block"]>=0 and r["recent"]==recent and r["verify"]==verify]
            print("recent", recent, "verify", verify, "median us",
                  {k:median(r[k] for r in group) for k in ("filter_us","verify_us","after_us","total_us")})
    for r in rows:
        if r["late"] and not r["inject"]:
            print("natural",r)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--export", type=Path, help="private folder containing final40.log and final41.log")
    args = parser.parse_args()
    files = {}
    for version in ("40","41"):
        path = DATA/f"linux{version}.csv.gz"
        initial = DATA/f"initial{version}.csv"
        if args.export:
            log = (args.export/f"final{version}.log").read_text()
            require("mixed queue: live scan" in log and "spawn serializer: 16 packet pairs" in log
                    and "Unhandled exception" not in log, "suite incomplete")
            data = "".join(line+"\n" for line in log.splitlines() if line.startswith("stage,"))
            samples = [line for line in log.splitlines() if line.startswith("initial,")]
            files[path] = gzip.compress(data.encode("ascii"),mtime=0)
            files[initial] = ("\n".join(samples)+"\n").encode("ascii")
        else:
            data = gzip.decompress(path.read_bytes()).decode("ascii")
            samples = initial.read_text().splitlines()
        require(len(samples)==32 and all(re.fullmatch(f"initial,{j}" + r"(?:,[0-9]+){6},1,-1", line)
                for j,line in enumerate(samples)), "incomplete initial check")
        print(version, "initial max us", max(int(line.split(",")[6]) for line in samples))
        report(check(data))
    require(not any(p.exists() for p in files), "use a clean output directory")
    for path, contents in files.items():
        path.parent.mkdir(parents=True,exist_ok=True)
        with path.open("xb") as out:
            out.write(contents)
