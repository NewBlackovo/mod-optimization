#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")/../.."
lab=$(mktemp -d)
trap 'rm -rf "$lab"' EXIT
for name in MetricsCsv QueueMembership; do
    path=ReboundGuard/CSharp/Shared/$name.cs
    git show ffabf50477025c2be491b1dce16dded18bae0489:$path > "$lab/base.txt"
    sed 's/namespace ReboundGuard/namespace Baseline/' "$lab/base.txt" > "$lab/Old$name.cs"
    cp "$path" "$lab"
done
cp tools/windowbench/Program.cs "$lab"
cd "$lab"
cat >test.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
</Project>
XML
dotnet build -c Release -p:UseSharedCompilation=false -p:UseAppHost=false -p:NuGetAudit=false >&2
dotnet bin/Release/net8.0/test.dll
