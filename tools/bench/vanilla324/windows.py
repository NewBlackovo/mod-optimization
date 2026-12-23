"""Run one disposable Windows server at a time. Requires the separate loopback startup hook."""
import argparse
import os
from pathlib import Path
import subprocess
import xml.etree.ElementTree as ET


def run(args):
    lab = args.lab.resolve(strict=True)
    hooks = [path.resolve(strict=True) for path in (args.loopback, args.probe)]
    if os.name != "nt" or not (lab/".ra-isolated-lab").is_file():
        raise ValueError("requires a private Windows lab marked .ra-isolated-lab")
    if [p.name for p in hooks] != ["loopback.dll", "Probe.dll"] or any(";" in str(p) for p in hooks):
        raise ValueError("supply the two test assemblies in separate build directories")
    config = {k.lower():v.lower() for k,v in ET.parse(lab/"serversettings.xml").getroot().attrib.items()}
    if config.get("ispublic") != "false" or config.get("enableupnp") != "false" or config.get("gamemodeidentifier") != "sandbox":
        raise ValueError("requires private Sandbox settings without UPnP")
    if (not 1 <= args.ticks <= 100000 or (args.ablation and args.ticks % 64)
            or (args.tag_pairs and (args.ablation or args.ticks % 32))):
        raise ValueError("invalid tick count")
    out = args.run.resolve()
    out.mkdir(parents=True, exist_ok=False)
    env = dict(os.environ, LOCALAPPDATA=str(lab/"local"), APPDATA=str(lab/"roaming"),
               USERPROFILE=str(lab/"user"), BARO_DIR=str(lab), DOTNET_PROCESSOR_COUNT="2",
               DOTNET_STARTUP_HOOKS=os.pathsep.join(map(str, hooks)), DOTNET_GCgen0size="0x1000000",
               EP_AUDIT_CSV=str(out/"ticks.csv"), RA_FIXED_TICKS=str(args.ticks), RA_WARMUP_TICKS="120",
               RA_SCAN_ABLATION=str(int(args.ablation)), RA_WINDOWS_COST=str(int(args.host)),
               RA_WORLD_COUNTS=str(int(args.world or args.activity)), RA_TAG_PAIRS=args.tag_pairs or "0",
               RA_ACTIVITY=str(int(args.activity)), RA_LINUX_CPU="0")
    for key in ("REBOUNDGUARD_PROFILE", "REBOUNDGUARD_SETTINGS", "RA_STEP_PAIRS", "DOTNET_ROOT",
                "EP_AUDIT_DURATION"):
        env.pop(key, None)
    flags = subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS
    cmd = [lab/"DedicatedServer.exe", "-name", "RALab", "-port", "47157", "-queryport", "47158",
           "-public", "false", "-enableupnp", "false", "-simpleio"]
    with (out/"log.txt").open("xb") as log, subprocess.Popen(
            cmd, cwd=lab, env=env, stdin=subprocess.PIPE, stdout=log,
            stderr=subprocess.STDOUT, creationflags=flags) as server:
        try:
            if server.wait(timeout=240+args.ticks*.5) != 0:
                raise RuntimeError("Dedicated server exited with " + str(server.returncode))
        finally:
            if server.poll() is None:
                server.kill()
                server.wait()
    if not (out/"ticks.csv.frames").is_file():
        raise RuntimeError("incomplete test, keep the log and use a new output directory")
    print("Completed", args.ticks, "steps. Validate the setup and counters before comparing.")


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    for name in ("lab", "loopback", "probe", "run"):
        p.add_argument(name, type=Path)
    p.add_argument("--ticks", type=int, default=1000)
    p.add_argument("--ablation", action="store_true")
    p.add_argument("--host", action="store_true", help="diagnostic run only")
    p.add_argument("--world", action="store_true", help="sample all three world counts every tick")
    p.add_argument("--activity", action="store_true", help="also record targets, joints, contacts and awake bodies")
    p.add_argument("--tag-pairs", choices=("ABBA","BAAB"), help="alternate four-step groups of tag screening")
    run(p.parse_args())
