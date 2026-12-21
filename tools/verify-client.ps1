# PowerShell 7 + .NET SDK 8, Windows. Run with a disposable -Scratch directory.
# Uses only local DLLs. Does not start the game or write to its installation.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $LuaCsDir,
    [Parameter(Mandatory)][string] $Scratch,
    [string] $Repo = (Split-Path -Parent $PSScriptRoot),
    [string] $ModDir,
    [string] $DotNet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$Repo = (Resolve-Path -LiteralPath $Repo).Path
if (!$ModDir) { $ModDir = Join-Path $Repo 'ReboundGuard' }
$source = (Resolve-Path -LiteralPath (Join-Path $ModDir 'CSharp')).Path
$game = (Resolve-Path -LiteralPath $GameDir).Path
$plugin = (Resolve-Path -LiteralPath (Join-Path $LuaCsDir 'Windows/Client')).Path
$public = (Resolve-Path -LiteralPath (Join-Path $LuaCsDir 'Content/Publicized/Windows')).Path
$run = (New-Item -ItemType Directory -Path (Join-Path $Scratch ('client-' + [guid]::NewGuid())) -Force).FullName
$envNames = 'TEMP','TMP','DOTNET_CLI_HOME','DOTNET_NOLOGO','DOTNET_CLI_TELEMETRY_OPTOUT','RG_TEST_CLIENT_EVENTS','RA_ROUND_CLIENT_DLL','RA_ROUND_LUACS'
$oldEnv = @{}
foreach ($key in $envNames) { $oldEnv[$key] = [Environment]::GetEnvironmentVariable($key) }
Push-Location -LiteralPath $run
try {
    $env:TEMP = $env:TMP = $run
    $env:DOTNET_CLI_HOME = Join-Path $run 'cli'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = $env:DOTNET_NOLOGO = '1'
    '<configuration><packageSources><clear /></packageSources></configuration>' | Set-Content NuGet.Config
    $checks = @()
    if (Test-Path "$source/Client/MapGeometry.cs") { $checks += 'geometrycheck' }
    if (Test-Path "$source/Client/LightGeometry.cs") { $checks += 'lightcheck' }
    if (Test-Path "$source/Shared/FreeIslandBatch.cs") { $checks += 'freeislandtest' }
    if (Test-Path "$source/Shared/ItemDispatch.cs") { $checks += 'dev2check' }
    if (Test-Path "$source/Shared/EntityIdPrefix.cs") { $checks += @('entity3check', 'crew3check') }
    if (Test-Path "$source/Server/RosterPackets.cs") { $checks += 'rosterclientcheck' }
    foreach ($tool in @('compilecheck','clientsmoke') + $checks) {
        $src = Join-Path $Repo "tools/$tool"
        New-Item -ItemType Directory $tool | Out-Null
        Get-ChildItem -LiteralPath $src -File | Where-Object { $_.Extension -in '.cs','.csproj' } |
            Copy-Item -Destination $tool
        & $DotNet build $tool -c Release -o "$run/out/$tool" "-p:GameDir=$game" "-p:PubDir=$public" "-p:LuaCsDir=$plugin" -p:Role=Client -p:NuGetAudit=false --disable-build-servers -v:q > "$tool-build.log"
        if ($LASTEXITCODE -ne 0) { throw "Inspect $run/$tool-build.log" }
    }
    $compile = & $DotNet out/compilecheck/compilecheck.dll CLIENT $source $public $plugin $game
    $compile | Where-Object { $_ -notmatch '^emitted ' } | Set-Content compile.log
    if ($LASTEXITCODE -ne 0 -or !($compile -match '^CLIENT: success=True; errors=0;') -or !(Test-Path ReboundGuardCheck_CLIENT.dll)) { throw "Inspect $run/compile.log" }
    foreach ($tool in $checks) {
        $testArgs = @("$run/ReboundGuardCheck_CLIENT.dll", $game, $plugin)
        if ($tool -eq 'rosterclientcheck') {
            $testArgs = @($game)
            $env:RA_ROUND_LUACS = $plugin
            $env:RA_ROUND_CLIENT_DLL = if (Test-Path "$source/Client/RoundLoadSubtitle.cs") { "$run/ReboundGuardCheck_CLIENT.dll" } else { $null }
            if ($env:RA_ROSTER_REPLAY) { $testArgs += (Resolve-Path -LiteralPath $env:RA_ROSTER_REPLAY).Path }
        }
        $result = & $DotNet "out/$tool/$tool.dll" @testArgs
        $result | Set-Content "$tool.log"
        if ($LASTEXITCODE) { throw "Inspect $run/$tool.log" }
        Write-Host "$tool passed"
    }
    $env:RG_TEST_CLIENT_EVENTS = '1'
    $lines = & $DotNet out/clientsmoke/clientsmoke.dll "$run/ReboundGuardCheck_CLIENT.dll" $game $plugin
    $lines | Set-Content smoke.log
    if ($LASTEXITCODE -ne 0 -or ($lines -match '(EXCEPTION|: False|/False|mismatches=[1-9])') -or
        !($lines -match 'LimbWearablesFastPath differential test: .*mismatches=0') -or
        !($lines -match '^ClientEventReceive: .*phaseChecks=ok')) { throw "Inspect $run/smoke.log" }
    if ((Test-Path "$source/Client/LateHistoryGuard.cs") -and
        !($lines -match '^ClientEventReceive: .*reload and unpatch passed')) { throw 'Missing guard regression checks' }
    @(
        "sdk=$(& $DotNet --version)"
        foreach ($pair in @(@('client',"$game/Barotrauma.dll"),@('server',"$game/DedicatedServer.dll"),
                @('core',"$game/BarotraumaCore.dll"),@('harmony',"$game/0Harmony.dll"),
                @('public-client',"$public/Barotrauma.dll"),@('luacs',"$plugin/LuaCsForBarotraumaPluginClient.dll"))) {
            if (Test-Path -LiteralPath $pair[1]) { $pair[0] + '=' + (Get-FileHash -LiteralPath $pair[1]).Hash }
        }
    ) | Set-Content inputs.txt
    Get-Content compile.log
    $lines | Select-Object -Last 7
    Write-Host "Client verification files in $run"
}
finally {
    Pop-Location
    foreach ($key in $envNames) { [Environment]::SetEnvironmentVariable($key,$oldEnv[$key]) }
}
