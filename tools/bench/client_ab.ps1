# Rebound Guard client A/B benchmark for a Windows PC (Windows PowerShell 5.1 or PowerShell 7).
# Fully automatic: for each run it starts the game's own DedicatedServer.exe on this PC, starts the
# game client with "-connect" so it joins by itself, starts a round, spawns monsters, measures, ends,
# closes both and collects the ReboundGuardReports files. Afterwards every setting it touched is
# restored and the test-only helper mod is removed.
#
# Needs: Steam running and logged in; Barotrauma installed from Steam; LuaCsForBarotrauma
# (2559634234) and Rebound Guard (3848036735, version 0.4.8 or newer) subscribed AND enabled in
# the game's mod list; the folder "rgbench" (test-only helper mod) next to this script.
# Do not use the PC while it runs (about 40 minutes): the game window must stay in front, because
# the client frame statistics pause while the window is not active.
#
# Usage:  powershell -ExecutionPolicy Bypass -File client_ab.ps1 [-GameDir "D:\...\Barotrauma"]
#         [-Species husk] [-Monsters 60] [-MeasureSeconds 180] [-OutDir "$env:USERPROFILE\Desktop\RG-ClientAB"]
#         [-Diagnostic]   one extra run after the A/B runs (not part of the comparison): per-entity draw timing
#                         (ProfileClientDraws=true) plus a 30 s dotnet-trace allocation sample of the client
#                         (needs dotnet-trace.exe next to this script; see the instructions).
param(
    [string]$GameDir = "",
    [string[]]$Profiles = @("baseline", "optimized", "optimized", "baseline", "baseline", "optimized"),
    [string]$Species = "husk",
    [int]$Monsters = 60,
    [int]$SettleSeconds = 30,
    [int]$MeasureSeconds = 180,
    [string]$OutDir = (Join-Path $env:USERPROFILE "Desktop\RG-ClientAB"),
    [switch]$Diagnostic
)
$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

function Log([string]$text) { $line = "[{0}] {1}" -f (Get-Date -Format "HH:mm:ss"), $text; Write-Host $line; Add-Content -LiteralPath (Join-Path $OutDir "run.log") -Value $line }

# ---------- locate the game ----------
function Find-GameDir {
    $roots = @()
    try { $roots += (Get-ItemProperty -Path "HKCU:\Software\Valve\Steam" -ErrorAction Stop).SteamPath } catch {}
    try { $roots += (Get-ItemProperty -Path "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam" -ErrorAction Stop).InstallPath } catch {}
    $libraries = @()
    foreach ($root in $roots | Where-Object { $_ }) {
        $root = $root -replace "/", "\"
        $libraries += $root
        $vdf = Join-Path $root "steamapps\libraryfolders.vdf"
        if (Test-Path $vdf) {
            foreach ($m in [regex]::Matches((Get-Content -Raw $vdf), '"path"\s+"([^"]+)"')) { $libraries += ($m.Groups[1].Value -replace "\\\\", "\") }
        }
    }
    foreach ($lib in $libraries | Select-Object -Unique) {
        $candidate = Join-Path $lib "steamapps\common\Barotrauma"
        if (Test-Path (Join-Path $candidate "Barotrauma.exe")) { return $candidate }
    }
    return $null
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
if (-not $GameDir) { $GameDir = Find-GameDir }
if (-not $GameDir -or -not (Test-Path (Join-Path $GameDir "Barotrauma.exe"))) { throw "Barotrauma folder not found; pass -GameDir" }
$ClientExe = Join-Path $GameDir "Barotrauma.exe"
$ServerExe = Join-Path $GameDir "DedicatedServer.exe"
if (-not (Test-Path $ServerExe)) { throw "DedicatedServer.exe not found in $GameDir" }
Log "game folder: $GameDir"

# ---------- preconditions ----------
if (-not (Get-Process -Name steam -ErrorAction SilentlyContinue)) { throw "Steam is not running" }
if (Get-Process -Name Barotrauma, DedicatedServer -ErrorAction SilentlyContinue) { throw "Close Barotrauma (client and server) before running the benchmark" }
$ConfigPath = Join-Path $GameDir "config_player.xml"
if (-not (Test-Path $ConfigPath)) { throw "config_player.xml not found (start the game once first)" }
$config = Get-Content -Raw -LiteralPath $ConfigPath
foreach ($id in "2559634234", "3848036735") { if ($config -notmatch $id) { throw "Workshop item $id is not enabled in the game's mod list" } }
$rgFilelist = [regex]::Match($config, 'path="([^"]*3848036735[^"]*filelist\.xml)"').Groups[1].Value
if ($rgFilelist) {
    $rgPath = if ([IO.Path]::IsPathRooted($rgFilelist)) { $rgFilelist } else { Join-Path $GameDir $rgFilelist }
    if (Test-Path $rgPath) {
        $version = [regex]::Match((Get-Content -Raw -LiteralPath $rgPath), 'modversion="([^"]+)"').Groups[1].Value
        Log "Rebound Guard installed version: $version"
        if ([version]$version -lt [version]"0.4.10") { throw "Rebound Guard $version is too old; update the Workshop item to 0.4.10 or newer" }
    }
}
$TraceExe = Join-Path $ScriptDir "dotnet-trace.exe"
if ($Diagnostic -and -not (Test-Path $TraceExe)) { throw "-Diagnostic needs dotnet-trace.exe next to the script" }
$BenchSource = Join-Path $ScriptDir "rgbench"
if (-not (Test-Path (Join-Path $BenchSource "filelist.xml"))) { throw "rgbench folder not found next to the script" }

# ---------- backups (restored in finally) ----------
$SettingsPath = Join-Path $GameDir "ReboundGuardSettings.txt"
$CommandsPath = Join-Path $GameDir "rgbench_commands.txt"
$StatusPath = Join-Path $GameDir "rgbench_status.txt"
$BenchTarget = Join-Path $GameDir "LocalMods\RGBench"
$Backup = Join-Path $OutDir "backup"
New-Item -ItemType Directory -Force -Path $Backup | Out-Null
Copy-Item -LiteralPath $ConfigPath -Destination (Join-Path $Backup "config_player.xml") -Force
$hadSettings = Test-Path $SettingsPath
if ($hadSettings) { Copy-Item -LiteralPath $SettingsPath -Destination (Join-Path $Backup "ReboundGuardSettings.txt") -Force }

Add-Type @"
using System; using System.Runtime.InteropServices;
public static class Win { [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
                          [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd); }
"@
function Focus($process) {
    try { $process.Refresh(); $h = $process.MainWindowHandle; if ($h -ne [IntPtr]::Zero) { [Win]::ShowWindow($h, 9) | Out-Null; [Win]::SetForegroundWindow($h) | Out-Null } } catch {}
}
function Status {
    $s = @{}
    if (Test-Path $StatusPath) { foreach ($line in Get-Content -LiteralPath $StatusPath -ErrorAction SilentlyContinue) { $kv = $line -split "=", 2; if ($kv.Count -eq 2) { $s[$kv[0]] = $kv[1] } } }
    return $s
}
function Send([string[]]$lines) {
    # The helper deletes the file after executing it; wait for a previous batch to be consumed.
    for ($i = 0; $i -lt 30 -and (Test-Path $CommandsPath); $i++) { Start-Sleep -Seconds 1 }
    Set-Content -LiteralPath $CommandsPath -Value $lines -Encoding ASCII
}
function WaitFor([scriptblock]$condition, [int]$seconds, [string]$what) {
    for ($i = 0; $i -lt $seconds; $i += 2) { if (& $condition) { return } Start-Sleep -Seconds 2 }
    throw "timed out waiting for: $what"
}
function Stop-All($client, $server) {
    if ($client -and -not $client.HasExited) { try { $client.CloseMainWindow() | Out-Null } catch {}; if (-not $client.WaitForExit(20000)) { $client.Kill() } }
    if ($server -and -not $server.HasExited) { Send @("exit"); if (-not $server.WaitForExit(30000)) { $server.Kill() } }
}

try {
    # install and enable the helper (test only; removed afterwards)
    if (Test-Path $BenchTarget) { Remove-Item -Recurse -Force -LiteralPath $BenchTarget }
    Copy-Item -Recurse -LiteralPath $BenchSource -Destination $BenchTarget
    if ($config -notmatch "LocalMods/RGBench/filelist.xml") {
        $patched = $config -replace "(<regularpackages>)", "`$1`r`n      <package path=`"LocalMods/RGBench/filelist.xml`" />"
        if ($patched -eq $config) { throw "could not find <regularpackages> in config_player.xml" }
        Set-Content -LiteralPath $ConfigPath -Value $patched -Encoding UTF8
    }

    $run = 0
    $plan = @($Profiles | ForEach-Object { @{ Profile = $_; Diagnostic = $false } })
    if ($Diagnostic) { $plan += @{ Profile = "optimized"; Diagnostic = $true } }
    foreach ($step in $plan) {
        $prof = $step.Profile; $diag = $step.Diagnostic
        $run++; $tag = if ($diag) { "diag_{0}" -f $prof } else { "run{0}_{1}" -f $run, $prof }
        Log "=== $tag ==="
        $settings = @("profile=$prof", "DetailedProfiling=true")
        if ($diag) { $settings += "ProfileClientDraws=true" }
        Set-Content -LiteralPath $SettingsPath -Value $settings -Encoding ASCII
        Remove-Item -LiteralPath $StatusPath, $CommandsPath -ErrorAction SilentlyContinue
        $runStart = Get-Date
        $server = $null; $client = $null
        try {
            $server = Start-Process -FilePath $ServerExe -WorkingDirectory $GameDir -WindowStyle Minimized -PassThru `
                -ArgumentList '-name RGBench -port 27015 -queryport 27016 -public false -nopassword -maxplayers 4'
            WaitFor { (Test-Path $StatusPath) } 300 "server ready (rgbench_status.txt)"
            Log "server ready"
            $client = Start-Process -FilePath $ClientExe -WorkingDirectory $GameDir -PassThru -ArgumentList '-connect "RGBench" localhost -skipintro'
            Start-Sleep -Seconds 15
            if ($client.HasExited) {
                # Steam may relaunch the exe itself (and drop the arguments): launch through Steam instead.
                Log "client exited right away; launching through Steam"
                $steam = (Get-Process -Name steam | Select-Object -First 1).Path
                Start-Process -FilePath $steam -ArgumentList '-applaunch 602960 -connect "RGBench" localhost -skipintro'
                WaitFor { Get-Process -Name Barotrauma -ErrorAction SilentlyContinue } 120 "client process"
                $client = Get-Process -Name Barotrauma | Select-Object -First 1
            }
            WaitFor { [int]((Status)["players"]) -ge 1 } 420 "client joined"
            Log "client joined"
            Start-Sleep -Seconds 10
            Send @("seed rgbench", "start")
            WaitFor { $s = Status; $s["round_running"] -eq "True" -and [int]$s["players_ingame"] -ge 1 } 420 "round running with the client in game"
            Log "round running"
            Start-Sleep -Seconds 15
            Send @("rgbench protect")
            Send (@(1..$Monsters | ForEach-Object { "spawn $Species inside" }))
            Log "spawned $Monsters x $Species; settling $SettleSeconds s"
            Focus $client
            Start-Sleep -Seconds $SettleSeconds
            Log "measuring $MeasureSeconds s (do not touch the PC)"
            $trace = $null
            if ($diag) {
                # Allocation sampling (GCAllocationTick, every ~100 KB, with stacks) of the client for 30 s.
                $traceFile = Join-Path $OutDir "diag_client.nettrace"
                $trace = Start-Process -FilePath $TraceExe -WindowStyle Minimized -PassThru `
                    -ArgumentList ('collect -p {0} --profile gc-verbose --duration 00:00:00:30 -o "{1}"' -f $client.Id, $traceFile)
            }
            for ($t = 0; $t -lt $MeasureSeconds; $t += 15) { Focus $client; Start-Sleep -Seconds 15 }
            if ($trace) { if (-not $trace.WaitForExit(120000)) { $trace.Kill() }; Log ("trace: " + $(if (Test-Path $traceFile) { "{0:N1} MB" -f ((Get-Item $traceFile).Length / 1MB) } else { "missing" })) }
            $s = Status; Log ("status: players_ingame={0} characters={1} monsters={2}" -f $s["players_ingame"], $s["characters"], $s["monsters"])
            Send @("end")
            Start-Sleep -Seconds 12
        }
        finally { Stop-All $client $server; Start-Sleep -Seconds 5 }
        $dest = Join-Path $OutDir $tag
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        Get-ChildItem -LiteralPath (Join-Path $GameDir "ReboundGuardReports") -File -ErrorAction SilentlyContinue |
            Where-Object { $_.LastWriteTime -ge $runStart } | Copy-Item -Destination $dest
        Log ("collected {0} files" -f (Get-ChildItem -LiteralPath $dest).Count)
    }
}
finally {
    # restore everything this script changed
    Copy-Item -LiteralPath (Join-Path $Backup "config_player.xml") -Destination $ConfigPath -Force
    if ($hadSettings) { Copy-Item -LiteralPath (Join-Path $Backup "ReboundGuardSettings.txt") -Destination $SettingsPath -Force }
    else { Remove-Item -LiteralPath $SettingsPath -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $CommandsPath, $StatusPath -ErrorAction SilentlyContinue
    if (Test-Path $BenchTarget) { Remove-Item -Recurse -Force -LiteralPath $BenchTarget }
    Log "settings restored, helper mod removed"
}

$zip = Join-Path (Split-Path -Parent $OutDir) ("RG-ClientAB-{0}.zip" -f (Get-Date -Format "yyyyMMdd_HHmm"))
$parts = @(Get-ChildItem -LiteralPath $OutDir | Where-Object { $_.Name -like "run*" -or $_.Name -like "diag*" } | ForEach-Object { $_.FullName })
Compress-Archive -Path $parts -DestinationPath $zip -Force
Log "done: $zip"
