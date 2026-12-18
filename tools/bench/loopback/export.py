"""Extract a reviewable subset from private, synthetic sandbox output only."""
from pathlib import Path
import re
import sys

source, destination = map(Path, sys.argv[1:3])
destination.mkdir(exist_ok=True, parents=True)


def save(name, lines):
    text = "\n".join(lines) + "\n"
    if re.search(r"(?i)[a-z]:[\\/]|users[\\/]|76561[0-9]{8}|@|(?:\d{1,3}\.){3}\d{1,3}:\d+", text):
        raise ValueError(f"Review for private details in {name}")
    (destination / name).write_bytes(text.encode("utf-8"))


def read(path):
    return path.read_text(encoding="utf-8-sig", errors="replace").splitlines()


for tag in sys.argv[3:]:
    if not re.fullmatch("[A-Za-z0-9_-]+", tag):
        raise ValueError("Invalid test name")
    run = source / tag
    server = read(run / "server.txt")
    (metrics,) = run.glob("*_metrics.csv")
    save(tag+".csv", read(metrics))
    for cp in [run / "bots.txt", *run.glob("visit*.txt")]:
        clients = read(cp)
        checked = clients
        # Preserve the scheduled shutdown in the export. The driver checks
        # live clients before sending end/exit, or exits on failed progress.
        if (tag in ("LongBase2","LongRC") and cp.name=="bots.txt" and "exit" in server and
                (tag=="LongBase2" or "end" in server[:server.index("exit")]) and
                "disconnects=3 last_error=Lab03: ServerShutdown" in clients[-1]):
            checked = clients[:-1]
        if (tag=="PosNewA" and cp.name=="bots.txt" and server[-2:]==["end","exit"]
                and "ingame=0" in clients[-1] and "disconnects=4 last_error=Lab08: ServerShutdown" in clients[-1]
                and "live=8 history=0 disconnects=0 last_error=none" in clients[-2]):
            save(tag+"-teardown.txt",server[-2:]+[clients[-1]])
            clients=checked=clients[:-1]
        if not any("last_error=none" in line for line in checked) or any(
                "last_error=" in line and "disconnects=0 last_error=none" not in line for line in checked):
            raise ValueError("Client check failed, keep failed-run logs separately")
        segments = [s[9:] for s in clients if s.startswith("[segment]")]
        if segments:
            if not all(re.fullmatch(r"\d+,\d+,\d+,[01],\d+", s) for s in segments):
                raise ValueError("unexpected trace field")
            save(tag+"-"+cp.stem+".csv", ["frozen,start,count,discard,last"]+segments)
        save(tag+"-"+("clients.txt" if cp.name == "bots.txt" else cp.name),
             [s for s in clients if not s.startswith("[segment]")])
    save(tag+"-scene.txt", [s for s in server if s.startswith((
        "Selected sub:", "[RGStress] bigserver:", "[RGStress] loose:", "[RGStress] fire:",
        "[RGStress] history target reached", "[RGStress] position ", "[RGStress] paired ", "[RGStress] characters=", "[RGStress] bodies=",
        "WARNING: event count very high", "WARNING: Entity events have been created during level generation",
        "Error loading item -", "WARNING: Running slowly", "WARNING: Received a REQUEST_STARTGAMEFINALIZE"))])
    if tag in ("LongBase2","LongRC"):
        save(tag+"-teardown.txt",server[server.index("exit")-int(tag=="LongRC"):])
    pairs = [s[7:] for s in server if s.startswith("[pairs]")]
    probe = [s[7:] for s in server if s.startswith("[probe]")]
    if probe:
        save(tag+"-probe.csv", ["window,total,early,zero,missing,future,elapsed,invalid,zero_missing,infinite_result,no_body,inventory"] + probe)
    if pairs:
        save(tag+"-pairs.csv", pairs)
    if tag.startswith(("Long","Churn","Pair","Pos","Verify")):
        (log,) = run.glob("*.log")
        build = [s.split(" (",1)[0] for s in read(log) if " loaded; version=" in s]
        if len(build)!=1 or not re.search(r"build=v\d+-(?:dev|rc)-\d+-\d+; game=1\.15\.40\.0; role=server;",build[0]):
            raise ValueError("Unexpected build metadata")
        save(tag+"-build.txt",build)
    if tag in ("Join1", "V1") or tag.startswith(("Half", "Long")):
        (log,) = run.glob("*.log")
        save(tag+"-network.txt", [s for s in read(log) if any(term in s for term in (
            "pending entity event index: installed;", "unique entity event index: installed;",
            "NetworkIntegrity cursor=", "last risk t=")) or (s.startswith("t=") and ("slot=3 " in s or "slot=4 " in s))])

    if tag.startswith("Churn") or tag=="LongEdge":
        (log,) = run.glob("*.log")
        save(tag+"-lifecycle.txt", [s for s in read(log) if any(term in s for term in (
            " ItemLifecycle ", " step health:", " worst step subsystem ms:", " subsystem timings (every invocation;"))])
