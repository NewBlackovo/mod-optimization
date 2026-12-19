"""Run a private, disposable native dedicated server and local protocol clients."""
import os
import re
import shutil
import subprocess as sp
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

root = Path(os.environ["RA_LAB_ROOT"]).resolve()
lab = root / "lab"
tag, n, duration = sys.argv[1], int(sys.argv[2]), int(sys.argv[3])
commands = sys.argv[4:]
if not re.fullmatch(r"[a-zA-Z0-9_-]+", tag) or not (1 <= n <= 32 and duration > 0):
    raise ValueError("Expected a new test name, 1..32 clients and positive duration")
if not (lab / ".ra-isolated-lab").is_file() or not (root / "bin/loopback/loopback.dll").is_file():
    raise ValueError("Prepare a private lab first")
out = root / tag
out.mkdir()
previous = set((lab / "ReboundGuardReports").glob("*"))
env = dict(os.environ, BARO_DIR=str(lab), LOCALAPPDATA=str(lab / "local"),
           APPDATA=str(lab / "roaming"), USERPROFILE=str(lab / "user"))
for name in ("REBOUNDGUARD_SETTINGS", "REBOUNDGUARD_PROFILE", "FAKE_JOIN_ONGOING", "FAKE_HISTORY_PAUSE_MS", "FAKE_HISTORY_DROP", "FAKE_TRACE_HISTORY", "FAKE_ACK_LAG_MS", "FAKE_STUCK_CLIENTS"):
    env.pop(name, None)


def proc(args, filename, **extra):
    with (out / filename).open("wb") as log:
        return sp.Popen(list(map(str, args)), cwd=lab, stdin=sp.PIPE, stdout=log,
                        stderr=sp.STDOUT, env=dict(env, **extra), creationflags=sp.CREATE_NO_WINDOW)


def read(name):
    return (out / name).read_text(encoding="utf-8", errors="replace")


def send(cmd):
    print(">", cmd, flush=True)
    server.stdin.write((cmd+"\n").encode())
    server.stdin.flush()


def wait_for(text, seconds, name="server.txt"):
    for _ in range(2*seconds):
        if server.poll() is not None:
            raise RuntimeError(f"Server stopped with code {server.returncode}")
        if text.lower() in read(name).lower():
            return
        time.sleep(.5)
    raise TimeoutError(text)


def clients(count, seconds, nickname, filename, **settings):
    process = proc(["dotnet", root / "bin/fakeclients/fakeclients.dll", "127.0.0.1",
                    "42751", count, seconds, nickname, "0"], filename, **settings)
    bots.append(process)
    return process


def check(name, count):
    samples = [s for s in read(name).splitlines() if " last_error=" in s]
    if (not samples or f" live={count} " not in samples[-1] or
            any("disconnects=0 last_error=none" not in s for s in samples)):
        raise RuntimeError("Client progress or connection check failed: " + name)


start = None
bots = []
server = proc([lab / "DedicatedServer.exe", "-name", "RALab", "-port", "42751",
               "-queryport", "42752", "-public", "false", "-enableupnp", "false", "-simpleio"],
              "server.txt", DOTNET_STARTUP_HOOKS=str(root / "bin/loopback/loopback.dll"))
try:
    wait_for("[lab] loopback only", 75)
    wait_for("LuaCs running state", 90)
    wait_for("test harness loaded", 45)
    main = clients(n, max(duration, 110)+100, "Lab", "bots.txt")
    time.sleep(12)
    wait_for(f"lobby={n} ", 32, "bots.txt")
    send("seed rgstress")
    time.sleep(.8)
    send("start")
    wait_for(f"ingame={n} ", 100, "bots.txt")
    time.sleep(3)
    for cmd in commands:
        send(cmd)
        time.sleep(3)
    if os.getenv("RA_LONG_HISTORY") == "1":
        wait_for("[RGStress] history target reached", 180)
        send("rgstress fire 6")
        seconds = int(os.getenv("RA_VISIT_SECONDS","54"))
        visitors = []
        for i in range(2 if os.getenv("RA_PAIR")=="1" else 1):
            name = f"visit{i}.txt"
            visitor = clients(1, seconds, f"Visitor{i}", name, FAKE_JOIN_ONGOING="1",
                              FAKE_HISTORY_PAUSE_MS=os.getenv("RA_VISIT_PAUSE","0") if i==0 else "0",
                              FAKE_HISTORY_DROP=os.getenv("RA_VISIT_DROP","0") if i==0 else "0",
                              FAKE_TRACE_HISTORY="1")
            visitors.append((visitor, name))
            if i==0 and os.getenv("RA_PAIR")=="1":
                wait_for("[history] frozen=", 25, name)
        for visitor, name in visitors:
            if visitor.wait(timeout=seconds+12):
                raise RuntimeError("Long history visitor failed")
            check(name, 1)
    elif os.getenv("RA_CROSS_HALF") == "1":
        wait_for("[RGStress] history target reached", 140)
        visitor = clients(1, 82, "Visitor", "visit0.txt", FAKE_JOIN_ONGOING="1", FAKE_HISTORY_PAUSE_MS="8000")
        wait_for("[history] frozen=", 25, "visit0.txt")
        send("rgstress fire 150")
        time.sleep(5)
        send("rgstress fire 6")
        if visitor.wait(timeout=90):
            raise RuntimeError("History client error")
        check("visit0.txt", 1)
    elif os.getenv("RA_REJOIN") == "1":
        time.sleep(23)
        for i in range(2):
            name = f"visit{i}.txt"
            visitor = clients(1, 34, "Visitor", name, FAKE_JOIN_ONGOING="1")
            if visitor.wait(timeout=43):
                raise RuntimeError("Late client error")
            check(name, 1)
            time.sleep(3)
    else:
        start = datetime.now(timezone.utc)
        sequence = os.getenv("RA_CAMPAIGN_AB")
        if os.getenv("RA_STEP_PAIRS") == "1":
            time.sleep(12)
            send("ra-step-pairs")
            wait_for("[step-pairs] done", duration)
        elif not sequence:
            time.sleep(duration)
        else:
            if sequence not in ("ABBA", "BAAB") or duration < 100:
                raise ValueError("Expected ABBA or BAAB and at least 100 seconds")
            # Same server, same round, same network code. Settings file is private to this lab.
            flags = ("ShareTargetPlans", "IndexPowerDispatch", "BatchFreeIslands", "ShareCrewCandidates")
            settings = lab / "ReboundGuardSettings.txt"
            backup = settings.read_bytes()
            intervals = []
            time.sleep(10)
            try:
                for phase in sequence:
                    switches = read("server.txt").count("live switch:")
                    for flag in flags:
                        send(f"rg set {flag} " + ("off" if phase == "A" else "on"))
                    for attempt in range(50):
                        if read("server.txt").count("live switch:") >= switches + len(flags):
                            break
                        time.sleep(.1)
                    else:
                        raise RuntimeError("Unconfirmed phase " + phase)
                    begin = datetime.now(timezone.utc)
                    time.sleep((duration - 10) / len(sequence))
                    intervals.append(f"{phase},{begin.isoformat()},{datetime.now(timezone.utc).isoformat()}")
                (out / "phases.csv").write_text("phase,start,end\n" + "\n".join(intervals) + "\n", encoding="ascii")
            finally:
                settings.write_bytes(backup)
        stop = datetime.now(timezone.utc)
    if main.poll() is not None:
        raise RuntimeError("Clients exited prematurely")
    check("bots.txt", n)
    if any(cmd.startswith(("rgstress positionpairs ", "rgstress missingpairs ", "rgstress batchpairs ", "rgstress networkpairs ", "rgstress wheelpairs ")) for cmd in commands):
        wait_for("[RGStress] paired complete", 10)
    if start is not None:
        # Only record healthy, complete timed runs. Separate later shutdown samples.
        (out / "period.txt").write_text(f"{start.isoformat()}\n{stop.isoformat()}\n"
                                        f"{n}\n{len(read('bots.txt').splitlines())}\n", encoding="ascii")
    send("rgstress players")
    send("rgstress report")
    time.sleep(2)
    send("end")
    time.sleep(4)
finally:
    if server.poll() is None:
        try:
            send("exit")
            server.wait(timeout=8)
        except (OSError, sp.TimeoutExpired):
            server.kill()
            server.wait()
    for process in bots:
        if process.poll() is None:
            process.kill()
            process.wait()
    for file in set((lab / "ReboundGuardReports").glob("*")) - previous:
        if file.is_file():
            shutil.copy2(file, out)
if not any(out.glob("*_metrics.csv")):
    raise RuntimeError("No measurements captured")
