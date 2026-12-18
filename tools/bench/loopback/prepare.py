"""Prepare a new Windows-only test copy, never an existing game directory."""
import os
import subprocess
import sys
from pathlib import Path
from shutil import copy2, copytree

repo = Path(__file__).resolve().parents[3]
game, luacs, root = (Path(arg).resolve() for arg in sys.argv[1:4])
mod = Path(sys.argv[4]).resolve() if len(sys.argv) > 4 else repo / "ReboundGuard"
if root.exists() or game in root.parents or luacs in root.parents or mod in root.parents:
    raise ValueError("Use a new scratch directory outside the input trees")
lab = root / "lab"
pub = luacs / "Content/Publicized/Windows"
for path in (game / "DedicatedServer.exe", pub / "DedicatedServer.dll", mod / "filelist.xml"):
    if not path.is_file():
        raise FileNotFoundError(path)
lab.mkdir(parents=True)
for project in ("loopback", "fakeclients"):
    src = Path(__file__).parent if project == "loopback" else repo / "tools/fakeclients"
    subprocess.run(["dotnet", "build", str(src), "-c", "Release", "-o", str(root / "bin" / project),
                    "-p:GameDir=" + str(game), "-p:PubDir=" + str(pub), "-p:NuGetAudit=false"], check=True)
for pattern in ("*.dll", "DedicatedServer.*json", "DedicatedServer.exe"):
    for path in game.glob(pattern):
        copy2(path, lab)
for name in ("Content", "x64"):
    copytree(game / name, lab / name)
(lab / "Data").mkdir()
for name in ("karmasettings.xml", "campaignsettings.xml", "forbiddenwordlist.txt", "languageoptions.xml",
             "permissionpresets_player.xml", "permissionpresets.xml", "PublicKey.dat", "dlc_catalog.xml"):
    if (game / "Data" / name).is_file():
        copy2(game / "Data" / name, lab / "Data")
for path, name in ((luacs, "LuaCsForBarotrauma"), (mod, "RA"), (repo / "tools/bench/rgstress", "RGStress")):
    copytree(path, lab / "LocalMods" / name)
config = lab / "Data/Mods/LuaCsForBarotrauma"
config.mkdir(parents=True)
(config / "SettingsData.xml").write_text("""<Configuration><LuaCsForBarotrauma>
<CsRunPolicy Value="Enabled"/><IsCsEnabledForSession Value="True"/><HideLuaCsFromServerList Value="True"/>
</LuaCsForBarotrauma></Configuration>""")
(lab / "config_player.xml").write_text("""<config language="English" sendanalytics="False"><contentpackages>
<corepackage path="Content/ContentPackages/Vanilla.xml"/><regularpackages>
<package path="LocalMods/LuaCsForBarotrauma/filelist.xml"/><package path="LocalMods/RA/filelist.xml"/>
<package path="LocalMods/RGStress/filelist.xml"/></regularpackages></contentpackages></config>""")
(lab / "serversettings.xml").write_text("""<serversettings ServerName="RALab" Port="42751" QueryPort="42752"
IsPublic="False" EnableUPnP="False" RequireAuthentication="False" MaxPlayers="16" SelectedSubmarine="Dugong"
GameModeIdentifier="sandbox" TickRate="20" AutoRestart="False" SaveServerLogs="False" RoundStartSyncDuration="15"
EventRemovalTime="15" AllowSpectating="True"/>""")
(lab / "ReboundGuardSettings.txt").write_text("profile=optimized\n")
(lab / ".ra-isolated-lab").touch()
