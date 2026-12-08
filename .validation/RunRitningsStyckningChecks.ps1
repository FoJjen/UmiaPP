param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$temp = Join-Path ([System.IO.Path]::GetTempPath()) ('UmiaPP-RitningsStyckning-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $temp | Out-Null
try {
	$project = [System.Security.SecurityElement]::Escape((Join-Path $root 'Entreprenad.AI.RitningsStyckning\Entreprenad.AI.RitningsStyckning.csproj'))
	$xml = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0-windows</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><ProjectReference Include="' + $project + '" /></ItemGroup></Project>'
	Set-Content -Path (Join-Path $temp 'RitningsStyckningChecks.csproj') -Value $xml -Encoding UTF8
	Copy-Item (Join-Path $PSScriptRoot 'RitningsStyckningChecks.cs.txt') (Join-Path $temp 'Program.cs')
	dotnet build (Join-Path $temp 'RitningsStyckningChecks.csproj') --configuration $Configuration --verbosity quiet --tl:off -p:UseAppHost=false
	if ($LASTEXITCODE -ne 0) { throw 'RitningsStyckning regression harness build failed.' }
	dotnet (Join-Path $temp "bin\$Configuration\net10.0-windows\RitningsStyckningChecks.dll")
	if ($LASTEXITCODE -ne 0) { throw 'RitningsStyckning regression checks failed.' }
}
finally {
	Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}
