"""Run a private, disposable native dedicated server and local protocol clients."""
from hashlib import sha256
import os
import re
import shutil
import subprocess as sp
import sys
import time
from datetime import datetime, timezone
from pathlib import Path
from xml.etree import ElementTree

root = Path(os.environ["RA_LAB_ROOT"]).resolve()
lab = root / "lab"
port = int(os.environ.get("RA_LAB_PORT","42751"))
if not 1024 <= port < 65535:
    raise ValueError("Invalid loopback port")
creation_flags = sp.CREATE_NO_WINDOW | (sp.BELOW_NORMAL_PRIORITY_CLASS if os.getenv("RA_ROUNDS") else 0)
tag, n, duration = sys.argv[1], int(sys.argv[2]), int(sys.argv[3])
commands = sys.argv[4:]
walk = os.getenv("RA_WALK", "0")
if walk not in ("0", "1"):
    raise ValueError("RA_WALK must be 0 (legacy stationary) or 1 (alternating movement input)")
if not re.fullmatch(r"[a-zA-Z0-9_-]+", tag) or not (1 <= n <= 32 and duration > 0):
    raise ValueError("Expected a new test name, 1..32 clients and positive duration")
if not (lab / ".ra-isolated-lab").is_file() or not (root / "bin/loopback/loopback.dll").is_file():
    raise ValueError("Prepare a private lab first")
# A launch without LuaCs can persist a 16-slot limit. Do not classify
# ServerFull during setup as a mid-round disconnect or a rejoin regression.
config = ElementTree.parse(lab / "serversettings.xml").getroot()
slots = int(next((v for k, v in config.attrib.items() if k.lower() == "maxplayers"), "16"))
needed = n + (os.environ.get("RA_REJOIN") == "1" and int(os.getenv("RA_ROUNDS", "1")) == 1)
if slots < needed:
    raise ValueError(f"Lab MaxPlayers={slots}, need {needed} slots including rejoin visitors")
out = root / tag
out.mkdir()
(out/"walk.txt").write_text(walk+"\n", encoding="ascii")
def source_id():
    # Keep the filename and source of every DLL-bound script in the digest.
    source = lab / "LocalMods" / "RA" / "CSharp"
    digest = sha256()
    for file in sorted(source.rglob("*.cs"), key=lambda f:f.as_posix().lower()):
        digest.update(file.relative_to(source).as_posix().encode("utf-8")+b"\0")
        digest.update(sha256(file.read_bytes().replace(b"\r\n",b"\n")).digest())
    return digest.hexdigest()


before = source_id()
previous = set((lab / "ReboundGuardReports").glob("*"))
env = dict(os.environ, BARO_DIR=str(lab), LOCALAPPDATA=str(lab / "local"),
           APPDATA=str(lab / "roaming"), USERPROFILE=str(lab / "user"))
for name in ("REBOUNDGUARD_SETTINGS", "REBOUNDGUARD_PROFILE", "FAKE_JOIN_ONGOING", "FAKE_HISTORY_PAUSE_MS", "FAKE_HISTORY_DROP", "FAKE_TRACE_HISTORY", "FAKE_ACK_LAG_MS", "FAKE_STUCK_CLIENTS"):
    env.pop(name, None)


def proc(args, filename, **extra):
    with (out / filename).open("wb") as log:
        return sp.Popen(list(map(str, args)), cwd=lab, stdin=sp.PIPE, stdout=log,
                        stderr=sp.STDOUT, env=dict(env, **extra), creationflags=creation_flags)


def read(name):
    return (out / name).read_text(encoding="utf-8", errors="replace")


def send(cmd):
    print(">", cmd, flush=True)
    server.stdin.write((cmd+"\n").encode())
    server.stdin.flush()


def wait_for(text, seconds, name="server.txt", offset=0):
    for _ in range(2*seconds):
        if server.poll() is not None:
            raise RuntimeError(f"Server stopped with code {server.returncode}")
        content = read(name).lower()
        if name == "server.txt" and ("duplicate plugin instance ignored" in content or
                                     "compilation failed" in content or content.count("test harness loaded") > 1):
            raise RuntimeError("Invalid LuaCs plugin load")
        if text.lower() in content[offset:]:
            return
        time.sleep(.5)
    raise TimeoutError(text)


def clients(count, seconds, nickname, filename, **settings):
    process = proc(["dotnet", root / "bin/fakeclients/fakeclients.dll", "127.0.0.1",
                    str(port), count, seconds, nickname, walk], filename, **settings)
    bots.append(process)
    return process


def check(name, count):
    samples = [s for s in read(name).splitlines() if " last_error=" in s]
    if os.getenv("FAKE_ROSTER_AUDIT") and (not samples or any("badRoster=0 " not in line for line in samples)
            or int(re.search(r"minRoster=(\d+)", samples[-1])[1]) < count):
        raise RuntimeError("Incomplete or invalid roster: " + name)
    if (not samples or f" live={count} " not in samples[-1] or
            any("disconnects=0 last_error=none" not in s for s in samples)):
        raise RuntimeError("Client progress or connection check failed: " + name)


def check_notices(number):
    flag = os.getenv("FAKE_ROUND_LOAD")
    if flag != "1":
        return
    rows = [s for s in read("bots.txt").splitlines() if s.startswith("[round-load]")]
    expected = 0 if os.getenv("RA_EXPECT_NO_NOTICE") == "1" else number
    if len(rows) != n * expected:
        raise RuntimeError(f"Round {number}: {len(rows)} notices, expected {n * expected}")
    received = [[] for _ in range(n)]
    pct = r"(?:0|[1-9][0-9]?|100)%"
    for line in rows:
        m = re.fullmatch(rf"\[round-load\] slot=(\d+) id=\d+ text=(CPU 单核 {pct}  内存 {pct})", line)
        if not m or int(m[1]) >= n:
            raise RuntimeError("Invalid server percentage line")
        received[int(m[1])].append(m[2])
    if any(len(row) != expected or row != received[0] for row in received):
        raise RuntimeError("Missing, duplicated or divergent server notice")
    print(f"checked round {number}: {n} slots, {len(rows)} cumulative notices", flush=True)


start = None
bots = []
server = proc([lab / "DedicatedServer.exe", "-name", "RALab", "-port", str(port),
               "-queryport", str(port+1), "-public", "false", "-enableupnp", "false", "-simpleio"],
              "server.txt", DOTNET_STARTUP_HOOKS=str(root / "bin/loopback/loopback.dll"))
try:
    wait_for("[lab] loopback only", 75)
    wait_for("LuaCs running state", 90)
    wait_for("test harness loaded", 45)
    # Fail before generating load if LuaCs skipped a package or loaded a different build.
    if os.getenv("RA_EXPECT_BUILD"):
        if read("server.txt").count("[RGStress] test harness loaded") != 1:
            raise RuntimeError("Not exactly one stress harness")
        wanted = "build=" + os.environ["RA_EXPECT_BUILD"] + ";"
        for attempt in range(45):
            if server.poll() is not None or "Runtime Accelerator: Compilation failed" in read("server.txt"):
                raise RuntimeError("Dedicated server or RA compilation failed")
            if any(wanted in f.read_text(encoding="utf-8", errors="replace")
                   for f in (lab/"ReboundGuardReports").glob("*.log") if f not in previous):
                break
            time.sleep(.5)
        else:
            raise RuntimeError("Missing expected build " + wanted)
    rounds = int(os.getenv("RA_ROUNDS", "1"))
    if not 1 <= rounds <= 100:
        raise ValueError("RA_ROUNDS must be in [1,100]")
    main = clients(n, max(duration, 110)+100+(rounds-1)*(duration+90), "Lab", "bots.txt")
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
    if os.getenv("RA_CAPTURE_SECONDS"):
        seconds = int(os.environ["RA_CAPTURE_SECONDS"])
        if not 1 <= seconds <= min(duration-2, 30):
            raise ValueError("Allow at least two seconds to flush the trace")
        send(f"rg capture start {seconds}")
    if rounds > 1:
        # Reuse the same dedicated process and transport connections. Require fresh
        # ENDGAME and STARTGAMEFINALIZE observations at every boundary.
        with (out/"rounds.csv").open("w", encoding="ascii") as table:
            print("round,start,end,bots", file=table)
            for number in range(1, rounds+1):
                if number > 1:
                    offset = len(read("bots.txt"))
                    transition = len(read("server.txt"))
                    send("end")
                    wait_for("GameServer.EndGame/4", 60, offset=transition)
                    wait_for(f"lobby={n} ", 60, "bots.txt", offset)
                    time.sleep(3)
                    offset = len(read("bots.txt"))
                    send("seed rgstress")
                    time.sleep(.8)
                    send("start")
                    wait_for(f"ingame={n} ", 90, "bots.txt", offset)
                    time.sleep(3)
                    for cmd in commands:
                        send(cmd)
                        time.sleep(3)
                begin = datetime.now(timezone.utc)
                time.sleep(duration)
                check("bots.txt", n)
                check_notices(number)
                print(f"{number},{begin.isoformat()},{datetime.now(timezone.utc).isoformat()},{n}",
                      file=table, flush=True)
    elif os.getenv("RA_LONG_HISTORY") == "1":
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
            if os.getenv("RA_DEV3_PAIRS") == "1":
                # Standalone measurement with all paths enabled, before any
                # toggles. Never mix the later ABBA blocks into this period.
                time.sleep(64)
                check("bots.txt", n)
                (out/"steady.txt").write_text(
                    f"{start.isoformat()}\n{datetime.now(timezone.utc).isoformat()}\n{n}\n"
                    f"{len(read('bots.txt').splitlines())}\n",encoding="ascii")
            else:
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
    if os.getenv("RA_EXPECT_BUILD") and (read("server.txt").count("[RGStress] test harness loaded") != 1 or
            "duplicate plugin instance ignored" in read("server.txt")):
        raise RuntimeError("More than one harness or RA plugin instance")
    if main.poll() is not None:
        raise RuntimeError("Clients exited prematurely")
    check("bots.txt", n)
    check_notices(rounds)
    if rounds > 1:
        (out/"rounds-complete.txt").write_text(
            f"{rounds}\n{n}\n{len(read('bots.txt').splitlines())}\n",encoding="ascii")
    if any(cmd.startswith(("rgstress positionpairs ", "rgstress missingpairs ", "rgstress batchpairs ", "rgstress networkpairs ", "rgstress wheelpairs ")) for cmd in commands):
        wait_for("[RGStress] paired complete", 10)
    if start is not None:
        # Only record healthy, complete timed runs. Separate later shutdown samples.
        (out / "period.txt").write_text(f"{start.isoformat()}\n{stop.isoformat()}\n"
                                        f"{n}\n{len(read('bots.txt').splitlines())}\n", encoding="ascii")
    send("rgstress players")
    send("rgstress report")
    if os.getenv("RA_STATUS") == "1":
        send("rg net")
        send("rg text")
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
if source_id() != before:
    raise RuntimeError("Source changed during run")
(out/"source.sha256").write_text(before+"\n",encoding="ascii")
if not any(out.glob("*_metrics.csv")):
    raise RuntimeError("No measurements captured")
