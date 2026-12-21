# Windows or Linux 1.15.40.0 target, PowerShell 7, SDK 8. Builds and runs in a separate scratch directory.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $GameDir,
    [Parameter(Mandatory)][string] $LuaCsDir,
    [Parameter(Mandatory)][string] $Scratch,
    [string] $ModDir,
    [ValidateSet('Windows','Linux')][string] $Target = 'Windows',
    [string] $DotNet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (!$ModDir) { $ModDir = Join-Path $repo 'ReboundGuard' }
$game = (Resolve-Path -LiteralPath $GameDir).Path
$src = (Resolve-Path -LiteralPath "$ModDir/CSharp").Path
$plugin = (Resolve-Path -LiteralPath "$LuaCsDir/$Target/Server").Path
$pub = (Resolve-Path -LiteralPath "$LuaCsDir/Content/Publicized/$Target").Path
$run = (New-Item -ItemType Directory -Path (Join-Path $Scratch ('server-' + $Target.ToLowerInvariant() + '-' + [guid]::NewGuid())) -Force).FullName
$old = @{}
foreach ($key in 'TEMP','TMP','DOTNET_CLI_HOME','REBOUNDGUARD_SETTINGS','REBOUNDGUARD_PROFILE','RA_PACKAGE_FILELIST') {
    $old[$key] = [Environment]::GetEnvironmentVariable($key)
}
Push-Location -LiteralPath $run
try {
    $env:TEMP = $env:TMP = $run
    $env:DOTNET_CLI_HOME = "$run/cli"
    $env:REBOUNDGUARD_SETTINGS = "$run/isolated.txt"
    $env:REBOUNDGUARD_PROFILE = 'optimized'
    if (Test-Path "$src/Server/TransferRead.cs") {
        $env:RA_PACKAGE_FILELIST = (Resolve-Path -LiteralPath "$src/../filelist.xml").Path
    }
    '<configuration><packageSources><clear /></packageSources></configuration>' | Set-Content NuGet.Config
    $tests = @('smoketest','lifecycletest','profilertest','activebodytest','eventtest')
    if (Test-Path "$src/Shared/PowerDispatch.cs") { $tests += 'campaigncheck' }
    if (Test-Path "$src/Shared/FreeIslandBatch.cs") { $tests += 'freeislandtest' }
    if (Test-Path "$src/Shared/ItemDispatch.cs") { $tests += 'dev2check' }
    if (Test-Path "$src/Shared/EntityIdPrefix.cs") { $tests += @('entity3check', 'crew3check', 'retention3check') }
    if (Test-Path "$src/Server/CampaignMetadataReuse.cs") { $tests += 'rejoincheck' }
    foreach ($tool in @('compilecheck') + $tests) {
        New-Item -ItemType Directory $tool | Out-Null
        Get-ChildItem -LiteralPath "$repo/tools/$tool" -File | Where-Object { $_.Extension -in '.cs','.csproj' } | Copy-Item -Destination $tool
        & $DotNet build $tool -c Release -o "$run/out/$tool" "-p:GameDir=$game" "-p:LuaCsDir=$plugin" "-p:PubDir=$pub" -p:Role=Server -p:NuGetAudit=false -v:q > "$tool-build.log"
        if ($LASTEXITCODE) { throw "Inspect $run/$tool-build.log" }
    }
    $result = & $DotNet out/compilecheck/compilecheck.dll SERVER $src $pub $plugin $game
    $result | Where-Object { $_ -notmatch '^emitted ' } | Set-Content compile.log
    if ($LASTEXITCODE -or !($result -match '^SERVER: success=True; errors=0;')) { throw "Inspect $run/compile.log" }
    Get-Content compile.log
    foreach($tool in $tests) {
        $testArgs = @("$run/ReboundGuardCheck_SERVER.dll", $game, $plugin)
        if ($tool -eq 'retention3check') { $testArgs = @('dev3') + $testArgs }
        $lines = & $DotNet "out/$tool/$tool.dll" @testArgs
        $lines | Set-Content "$tool.log"
        if ($LASTEXITCODE -or ($lines -match 'EXCEPTION|^FAIL ')) { throw "Inspect $run/$tool.log" }
        Write-Host "$tool passed"
    }
    Write-Host "Server verification files in $run"
} finally {
    Pop-Location
    foreach($key in $old.Keys) { [Environment]::SetEnvironmentVariable($key,$old[$key]) }
}
