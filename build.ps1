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
    $filter = if ($Live) { @() } else { @('--filter', 'Kategori!=GercekLive&Kategori!=GercekLiveYazma&Kategori!=GercekEkran') }
    Invoke-Dotnet test tests/Overtone.Pilot.Tests --no-restore @filter
    # Köprünün Live içinde çalışan Python kısmı. Python yoksa atlanır.
    $python = @((Join-Path $env:USERPROFILE 'ableton-mcp\venv\Scripts\python.exe'), (Get-Command python -ErrorAction SilentlyContinue).Source) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if ($python) { & $python -B tests/bridge/test_bridge.py; if ($LASTEXITCODE) { throw 'kopru testleri basarisiz' } } else { Write-Host 'Python yok, kopru testleri atlandi.' }
}

$out = Join-Path $PSScriptRoot 'publish\win-x64'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
Invoke-Dotnet publish src/Overtone.Pilot.App -c Release -r win-x64 --self-contained true -o $out
Copy-Item README.md, README.tr.md, LICENSE, samples -Destination $out -Recurse -Force -ErrorAction SilentlyContinue
$exe = Join-Path $out 'OvertonePilot.exe'
# Açılış kaydı: EXE, görünmeyen ayrı bir masaüstünde boş veriyle bir kez açılıp kapanır; yeni sürümün ilk açılışı da hızlı olur.
if (Get-Process OvertonePilot -ErrorAction SilentlyContinue) { Write-Host 'Pilot acik, acilis kaydi atlandi; ilk acilista kendisi olusur.' }
else {
    $tool = Join-Path $env:TEMP 'overtone-olcum'
    $empty = New-Item -ItemType Directory -Force (Join-Path $tool 'bos')
    Invoke-Dotnet build tests/olcum -c Release -v q "-p:Pilot=$out" -o (Join-Path $tool 'bin') "-p:BaseIntermediateOutputPath=$($tool -replace '\\','/')/obj/"
    & (Join-Path $tool 'bin\Overtone.Pilot.Tests.exe') kayit $empty.FullName $out
    if ($LASTEXITCODE) { Write-Host 'Acilis kaydi alinamadi; paket yine calisir.' }
}
Write-Host "`nHazir: $exe"
