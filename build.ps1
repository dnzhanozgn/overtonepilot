# Overtone Pilot: derle, sına, Windows x64 için paketle.
#   .\build.ps1              testler + publish\win-x64
#   .\build.ps1 -SkipTests   yalnız paket
#   .\build.ps1 -Live        açık Live setini salt okunur sınayan testi de çalıştırır
param([switch]$SkipTests, [switch]$Live)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Set-Location $PSScriptRoot

# Önce kullanıcıya kurulu SDK, yoksa PATH'teki.
$own = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
$dotnet = if (Test-Path $own) { $env:DOTNET_ROOT = Split-Path $own; $own } else { 'dotnet' }
function Invoke-Dotnet { & $dotnet @args; if ($LASTEXITCODE) { throw "dotnet $($args[0]) basarisiz ($LASTEXITCODE)" } }

if (-not $SkipTests) {
    Invoke-Dotnet restore OvertonePilot.slnx --locked-mode
    $filter = if ($Live) { @() } else { @('--filter', 'Kategori!=GercekLive&Kategori!=GercekEkran') }
    Invoke-Dotnet test tests/Overtone.Pilot.Tests --no-restore @filter
}

$out = Join-Path $PSScriptRoot 'publish\win-x64'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
Invoke-Dotnet publish src/Overtone.Pilot.App -c Release -r win-x64 --self-contained true -o $out
Copy-Item README.md, samples -Destination $out -Recurse -Force -ErrorAction SilentlyContinue
$exe = Join-Path $out 'OvertonePilot.exe'
Write-Host "`nHazir: $exe"
