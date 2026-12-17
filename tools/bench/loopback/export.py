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
        if not any("last_error=none" in line for line in clients) or any(
                "last_error=" in line and "disconnects=0 last_error=none" not in line for line in clients):
            raise ValueError("Client check failed, keep failed-run logs separately")
        save(tag+"-"+("clients.txt" if cp.name == "bots.txt" else cp.name), clients)
    save(tag+"-scene.txt", [s for s in server if s.startswith((
        "Selected sub:", "[RGStress] bigserver:", "[RGStress] loose:", "[RGStress] fire:",
        "[RGStress] history target reached", "[RGStress] position ", "[RGStress] paired ", "[RGStress] characters=", "[RGStress] bodies=",
        "WARNING: event count very high", "WARNING: Entity events have been created during level generation",
        "Error loading item -", "WARNING: Running slowly", "WARNING: Received a REQUEST_STARTGAMEFINALIZE"))])
    pairs = [s[7:] for s in server if s.startswith("[pairs]")]
    probe = [s[7:] for s in server if s.startswith("[probe]")]
    if probe:
        save(tag+"-probe.csv", ["window,total,early,zero,missing,future,elapsed,invalid,zero_missing,infinite_result,no_body,inventory"] + probe)
    if pairs:
        save(tag+"-pairs.csv", pairs)
    if tag in ("Join1", "V1") or tag.startswith("Half"):
        (log,) = run.glob("*.log")
        save(tag+"-network.txt", [s for s in read(log) if any(term in s for term in (
            "pending entity event index: installed;", "unique entity event index: installed;",
            "NetworkIntegrity cursor=", "last risk t=")) or (s.startswith("t=") and ("slot=3 " in s or "slot=4 " in s))])
