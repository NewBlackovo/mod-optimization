"""Keep synthetic round evidence for a separate, reproducible check. Only run on loopback labs."""
import csv
import re
import sys
from pathlib import Path


def export(folder, target):
    def read(path):
        return path.read_text(encoding="utf-8-sig").splitlines()
    def save(name, lines):
        text="\n".join(lines)+"\n"
        if re.search(r"(?i)[a-z]:[\\/]|users[\\/]|76561[0-9]{8}|@|(?:\d{1,3}\.){3}\d{1,3}:\d+",text):
            raise ValueError("private details "+name)
        (target/name).write_bytes(text.encode("utf-8"))

    target.mkdir(parents=True,exist_ok=True)
    server=read(folder/"server.txt")
    if not any("[lab] loopback only" in line for line in server):
        raise ValueError("expected loopback lab")
    rounds,peers,samples=map(int,read(folder/"rounds-complete.txt"))
    anchors=read(folder/"rounds.csv")
    bots=read(folder/"bots.txt")[:samples]
    if (len(list(csv.DictReader(anchors)))!=rounds or len(bots)!=samples or
            not all(line.startswith("[fake] ") and line.endswith("disconnects=0 last_error=none") for line in bots)
            or f" live={peers} " not in bots[-1]):
        raise ValueError("incomplete round/connection evidence")
    commands=[s for s in server if s in {"start","seed rgstress","rgstress loose 300","end"}]
    if commands!=["seed rgstress","start","rgstress loose 300","end"]*rounds:
        raise ValueError("unexpected round sequence")
    (metrics,)=folder.glob("*_metrics.csv")
    (log,)=folder.glob("*.log")
    records=[s.split(" (",1)[0] for s in read(log)
             if " loaded; version=" in s or " memory: managed_live_mb=" in s or " RoundRetention phase=" in s]
    save("run_metrics.csv",read(metrics))
    save("run.log",records)
    save("commands.txt",commands)
    save("rounds.csv",anchors)
    save("clients.txt",bots)
    save("source.sha256",read(folder/"source.sha256"))
    print(target.name,rounds,"rounds",peers,"peers",samples,"observations")


if __name__=="__main__":
    export(Path(sys.argv[1]),Path(sys.argv[2]))
