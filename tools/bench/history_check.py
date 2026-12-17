"""Assert the observed successful and stalled loopback histories from exported data."""
from pathlib import Path
import re
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("docs/bench-data/ra-0512")


def fields(s):
    return dict(re.findall(r"(\w+)=([^\s;]+)", s))


def require(ok, msg):
    if not ok:
        raise ValueError(msg)


def check(tag, enabled):
    def lines(name):
        return (root / (tag + "-" + name + ".txt")).read_text(encoding="utf-8-sig").splitlines()
    visitor = lines("visit0")
    head = fields(next(s for s in visitor if s.startswith("[history]")))
    end = int(head["frozen"])
    require(0 < end <= 32768 and head["pauseMs"] == "8000", tag + " preconditions")
    residents = [fields(s) for s in lines("clients") if "last_error=" in s]
    ticks = [fields(s) for s in visitor if "last_error=" in s]
    require(len(ticks) >= 8 and int(ticks[-1]["t"].rstrip("s")) >= 79, "insufficient observation")
    for tick in residents + ticks:
        require(tick["last_error"] == "none" and tick["disconnects"] == "0", "connection lost")
    require(all(r["live"] == "3" for r in residents[-8:]), "residents not continuously live")
    logs = lines("network")
    flight = [fields(s) for s in logs if s.startswith("t=") and "slot=3 " in s]
    flight = [r for r in flight if int(r["frozen"]) == end and r["firstLive"] == head["firstLive"]]
    final = fields([s for s in logs if "NetworkIntegrity cursor=" in s][-1])
    require(final["cursor"] == str(enabled) and final["copy"] == "True" and final["observerFailed"] == "False",
            "incorrect activation")
    half = [r for r in flight if r["mid"] == "True" and int(r["history"])-int(r["ack"]) >= 32768]
    require(half, "no sampled half crossing")
    if enabled:
        require(any(int(s["selected"]) > 0 for s in half) and int(final["halfCrossings"]) > 0,
                "no selection in half window")
        require(ticks[-1]["live"] == "1" and int(ticks[-1]["history"]) == end and int(ticks[-1]["events"]) > end,
                "did not receive complete history and live events")
        require(flight[-1]["mid"] == "False" and int(flight[-1]["ack"]) > int(head["firstLive"]), "no live ACK")
    else:
        require(all(t["live"] == "0" for t in ticks) and 0 < int(ticks[-1]["history"]) < end,
                "negative control did not stall")
        require(len({t["history"] for t in ticks[-5:]}) == 1, "progress continued")
        require(any(s["selected"] == "0" and int(s["unchangedSec"]) >= 45 for s in half),
                "no sustained empty selection")
    print(tag, "frozen", end, "client history", ticks[-1]["history"], "live", ticks[-1]["live"],
          "last server ACK", flight[-1]["ack"], "crossing calls", final["halfCrossings"],
          "max observed unchanged seconds", max(int(s["unchangedSec"]) for s in half))


check("Half1", True)
check("HalfNoCursor", False)
print("PASS observed history catch-up and stalled negative control")
