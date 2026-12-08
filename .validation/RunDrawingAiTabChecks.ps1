param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$temp = Join-Path ([System.IO.Path]::GetTempPath()) ('UmiaPP-DrawingAiTab-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $temp | Out-Null
try {
	$project = [System.Security.SecurityElement]::Escape((Join-Path $root 'UmiaPP.csproj'))
	$xml = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0-windows</TargetFramework><UseWPF>true</UseWPF><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><ProjectReference Include="' + $project + '" /></ItemGroup></Project>'
	Set-Content -Path (Join-Path $temp 'DrawingAiTabChecks.csproj') -Value $xml -Encoding UTF8
	Copy-Item (Join-Path $PSScriptRoot 'DrawingAiTabChecks.cs.txt') (Join-Path $temp 'Program.cs')
	# Output goes to the temp folder so a running UmiaPP.exe cannot lock the build.
	$out = Join-Path $temp 'out'
	dotnet build (Join-Path $temp 'DrawingAiTabChecks.csproj') --configuration $Configuration --verbosity quiet --tl:off -p:UseAppHost=false -o $out
	if ($LASTEXITCODE -ne 0) { throw 'Drawing AI tab regression harness build failed.' }
	dotnet (Join-Path $out 'DrawingAiTabChecks.dll')
	if ($LASTEXITCODE -ne 0) { throw 'Drawing AI tab regression checks failed.' }
}
finally {
	Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}
