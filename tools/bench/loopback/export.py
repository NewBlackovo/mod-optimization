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
    if tag.startswith("Profile3Items"):
        for glob, suffix, header in (
                ("rg_capture_*.items.csv","items","entity_id,prefab,content_package,"),
                ("rg_capture_*.context.csv","context","sample,items,characters,"),
                ("rg_capture_*.csv","capture","sample,utc,source,")):
            (file,) = [f for f in run.glob(glob) if read(f)[0].startswith(header)]
            save(tag+"-"+suffix+".csv",read(file))
    if (run/"source.sha256").is_file():
        digest = read(run/"source.sha256")
        if len(digest)!=1 or not re.fullmatch("[a-f0-9]{64}",digest[0]):
            raise ValueError("Invalid source digest")
        save(tag+"-source.sha256",digest)
    timed=(run / "period.txt").is_file()
    if timed:
        period=read(run / "period.txt")
        start,stop,n,sample_lines=period
        if not n.isdigit() or not sample_lines.isdigit():
            raise ValueError("Invalid timed run")
        save(tag+"-period.txt",period)
    if "[step-pairs] done" in server:
        if (run/"steady.txt").is_file():
            save(tag+"-steady.txt",read(run/"steady.txt"))
            save(tag+"-activation.txt",[s for s in server if s.startswith("[step-pairs]")])
        blocks = [s.removeprefix("[step-block] ") for s in server if s.startswith("[step-block] ")]
        save(tag+"-steps.csv", ["period,block,mode,steps,total_ms,bytes"] + blocks)
    if tag in {"Crew16", "Crew32", "Dense32", "Loose32", "OldDense32", "RepeatOld32", "RepeatDense32",
               "Full16", "Full32", "Mod3", "TsmDev2", "ProfileCrew"}:
        (log,) = run.glob("*.log")
        prefixes = ("crew Get", "crew item selection:", "live item dispatch:", "removal queue:",
                    "component types:", "item property defaults:", "network scope:", "ItemLifecycle peakQueue ",
                    "ItemLifecycle total ", "subsystem timings (")
        details = [s.split(" ", 1)[1] for s in read(log) if " " in s and s.split(" ", 1)[1].startswith(prefixes)]
        details += [s for s in server if s.startswith(("[step-pairs]", "[RGStress] crew protection", "rgstress humans ",
                                                        "[SV] [Lua] - Run LocalMods/TSM/Lua/Autorun/"))]
        save(tag+"-paths.txt", details)
    if (run / "phases.csv").is_file():
        phases = read(run / "phases.csv")
        flags = ("ShareTargetPlans", "IndexPowerDispatch", "BatchFreeIslands", "ShareCrewCandidates")
        switches = [line.split("live switch: ", 1)[1] for line in server if "live switch: " in line]
        if switches != [f"{flag}={row[0] == 'B'}" for row in phases[1:] for flag in flags]:
            raise ValueError("Switches do not match phase log")
        save(tag+"-phases.csv", phases)
    if tag.startswith("One"):
        (log,) = run.glob("*.log")
        prefixes = ("item target plans:", "power component dispatch:", "crew item selection:",
                    "free island SIMD:", "network scope:", "live switch:")
        paths = [line.split(" ", 1)[1] for line in read(log) if " " in line and line.split(" ", 1)[1].startswith(prefixes)]
        paths += [line for line in server if line.startswith("Error loading item - item prefab ")]
        if tag == "OneTsm1":
            paths += [line for line in server if "Compiling assembly for InternalsAwareAssembly, in ContentPackage T.S.M" in line
                      or line.startswith("[SV] [Lua] - Run LocalMods/TSM/Lua/Autorun/")]
        save(tag+"-paths.txt", paths)
    for cp in [run / "bots.txt", *run.glob("visit*.txt")]:
        clients = read(cp)
        if timed and cp.name=="bots.txt":
            tail=clients[int(sample_lines):]
            clients=clients[:int(sample_lines)]
            if len(clients)!=int(sample_lines) or f" live={n} " not in clients[-1]:
                raise ValueError("Missing healthy pre-shutdown client sample")
            if tail:
                if not ("end" in server and "exit" in server and server.index("end")<server.index("exit")):
                    raise ValueError("Unexpected teardown")
                if any("last_error=none" not in line and "ServerShutdown" not in line for line in tail):
                    raise ValueError("Unexpected client failure after timing")
                save(tag+"-teardown.txt",["end","exit"]+tail)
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
    if re.fullmatch(r"(?:D[23]|Verify3|Mixed3|Long3|Profile3|Pair3|RC4Crew|Off3Crew)[a-zA-Z0-9_-]+", tag):
        (log,) = run.glob("*.log")
        events = ("step health:", "ItemLifecycle ", "PathFrontier ", "RoundRetention ",
                  "position interval shortcut:", "component types:", "item property defaults:",
                  "removal queue:", "subsystem timings (", "worst step subsystem ms:",
                  "crew item selection:", "CharacterTiming", "effect_", "network scope:",
                  "NetworkIntegrity ", "item XML", "attribute scan:", "entity ID prefix:")
        save(tag+"-paths.txt", [s for s in read(log) if " " in s and s.split(" ",1)[1].startswith(events)])
        save(tag+"-commands.txt", [line for line in server if line.startswith(("rgstress ", "[RGStress] crew protection"))])
        status = [s for s in server if s.startswith(("[实际生效]", "[部分回退]", "[安装受阻]", "[已安装等待负载]",
                  "[配置关闭]", "[验证失败停用]", "网络生效情况 ·", "跨轮清理 ·", "[SV] [Lua] - Run LocalMods/TSM/Lua/Autorun/",
                  "[SV] [Lua] - Run LocalMods/PerfFix/Lua/"))]
        if status:
            save(tag+"-status.txt", status)
    if tag in ("LongBase2","LongRC"):
        save(tag+"-teardown.txt",server[server.index("exit")-int(tag=="LongRC"):])
    if timed:
        packets=["total,limit,client_list,chat,positions"]
        for i,line in enumerate(server):
            if line.startswith("Maximum packet size exceeded"):
                fields = re.fullmatch(r"Maximum packet size exceeded \((\d+) > (\d+)\)",line)
                if fields is None:
                    raise ValueError("Unexpected packet warning")
                details=[]
                for name,s in zip(("Client list","Chat message","Position update"),server[i+1:i+4]):
                    m=re.fullmatch(r"  "+name+r" size: (\d+) bytes",s)
                    if m is None:
                        raise ValueError("Unexpected packet details")
                    details.append(m[1])
                packets.append(",".join([fields[1],fields[2],*details]))
        if len(packets)>1:
            save(tag+"-warnings.csv",packets)
    pairs = [s[7:] for s in server if s.startswith("[pairs]")]
    probe = [s[7:] for s in server if s.startswith("[probe]")]
    if probe:
        save(tag+"-probe.csv", ["window,total,early,zero,missing,future,elapsed,invalid,zero_missing,infinite_result,no_body,inventory"] + probe)
    if pairs:
        save(tag+"-pairs.csv", pairs)
    if timed or tag.startswith(("Long","Churn","Pair","Pos","Verify")):
        (log,) = run.glob("*.log")
        build = [s.split(" (",1)[0] for s in read(log) if " loaded; version=" in s]
        if len(build)!=1 or not re.search(r"build=v\d+-(?:dev|rc)-\d+-\d+; game=1\.15\.40\.0; role=server;",build[0]):
            raise ValueError("Unexpected build metadata")
        save(tag+"-build.txt",build)
        if tag.startswith("Verify15"):
            status = [s for s in read(log) if " live event templates not installed:" in s or
                      " live write templates and native packet length preflight installed" in s]
            if len(status)!=1:
                raise ValueError("No unique template install outcome")
            save(tag+"-install.txt",status)
    if tag in ("Join1", "V1") or tag.startswith(("Half", "Long")):
        (log,) = run.glob("*.log")
        save(tag+"-network.txt", [s for s in read(log) if any(term in s for term in (
            "pending entity event index: installed;", "unique entity event index: installed;",
            "NetworkIntegrity cursor=", "last risk t=")) or (s.startswith("t=") and ("slot=3 " in s or "slot=4 " in s))])

    if tag.startswith("Churn") or tag=="LongEdge":
        (log,) = run.glob("*.log")
        save(tag+"-lifecycle.txt", [s for s in read(log) if any(term in s for term in (
            " ItemLifecycle ", " step health:", " worst step subsystem ms:", " subsystem timings (every invocation;"))])
