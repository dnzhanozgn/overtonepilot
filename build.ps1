# Overtone Pilot: derle, sına, Windows x64 için paketle.
#   .\build.ps1              testler + publish\win-x64
#   .\build.ps1 -SkipTests   yalnız paket
#   .\build.ps1 -Zip        paylaşılacak ZIP'i de üretir: publish\OvertonePilot-<sürüm>-win-x64.zip
#   .\build.ps1 -Setup      kurulum dosyasını da üretir: publish\OvertonePilot-Setup.exe
#   .\build.ps1 -Out <klasör>  paketi başka bir klasöre üretir
#   .\build.ps1 -Live        açık Live setini salt okunur sınayan testi de çalıştırır
#   .\build.ps1 -LiveYazma   yalnız kaydedilmemiş ya da "Pilot Deneme" adlı boş sette yazıp geri alan denemeyi çalıştırır, paket üretmez
param([switch]$SkipTests, [switch]$Live, [switch]$LiveYazma, [switch]$Zip, [switch]$Setup, [string]$Out = 'publish\win-x64')
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Set-Location $PSScriptRoot

# Önce kullanıcıya kurulu SDK, yoksa PATH'teki.
$own = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
$dotnet = if (Test-Path $own) { $env:DOTNET_ROOT = Split-Path $own; $own } else { 'dotnet' }
function Invoke-Dotnet { & $dotnet @args; if ($LASTEXITCODE) { throw "dotnet $($args[0]) basarisiz ($LASTEXITCODE)" } }

if ($LiveYazma) {
    $env:OVERTONE_LIVE_WRITE = (New-Item -ItemType Directory -Force 'artifacts\live-deneme').FullName
    Invoke-Dotnet build tests/Overtone.Pilot.Tests -v q
    # Pilot'la gelen sunucu denensin.
    if ((Test-Path artifacts\live) -and -not (Test-Path tests\Overtone.Pilot.Tests\bin\Debug\net10.0-windows\live)) { Copy-Item artifacts\live tests\Overtone.Pilot.Tests\bin\Debug\net10.0-windows\live -Recurse }
    Invoke-Dotnet test tests/Overtone.Pilot.Tests --no-build --filter 'Kategori=GercekLiveYazma' --logger 'console;verbosity=detailed'
    return
}

if (-not $SkipTests) {
    Invoke-Dotnet restore OvertonePilot.slnx --locked-mode
    $filter = if ($Live) { @() } else { @('--filter', 'Kategori!=GercekLive&Kategori!=GercekLiveYazma&Kategori!=GercekEkran') }
    Invoke-Dotnet test tests/Overtone.Pilot.Tests --no-restore @filter
    # Köprünün Live içinde çalışan Python kısmı. Python yoksa atlanır.
    $python = @((Join-Path $env:USERPROFILE 'ableton-mcp\venv\Scripts\python.exe'), (Get-Command python -ErrorAction SilentlyContinue).Source) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if ($python) { & $python -B tests/bridge/test_bridge.py; if ($LASTEXITCODE) { throw 'kopru testleri basarisiz' } } else { Write-Host 'Python yok, kopru testleri atlandi.' }
}

$out = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot $Out))
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
Invoke-Dotnet publish src/Overtone.Pilot.App -c Release -r win-x64 --self-contained true -o $out
Copy-Item README.md, README.tr.md, LICENSE, THIRD-PARTY-NOTICES.txt, samples -Destination $out -Recurse -Force
# Paket .NET'i içerir; koşulları da yanında durur.
$sdk = Split-Path (Get-Command $dotnet).Source
$licenses = New-Item -ItemType Directory -Force (Join-Path $out 'licenses')
foreach ($f in 'LICENSE.txt', 'ThirdPartyNotices.txt') { Copy-Item (Join-Path $sdk $f) (Join-Path $licenses "dotnet-$f") }
# Live sunucusu. Girdileri değişmedikçe yeniden kurulmaz.
$server = Join-Path $PSScriptRoot 'artifacts\live'
$stamp = ((Get-ChildItem live -File | Sort-Object Name | ForEach-Object { (Get-FileHash $_.FullName).Hash }) -join '')
if (-not (Test-Path "$server.txt") -or -not (Test-Path $server) -or [IO.File]::ReadAllText("$server.txt") -ne $stamp) {
    & (Join-Path $PSScriptRoot 'live\build.ps1') -Out $server
    [IO.File]::WriteAllText("$server.txt", $stamp)
}
Copy-Item $server (Join-Path $out 'live') -Recurse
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
if ($Zip) {
    $version = (Get-Item $exe).VersionInfo.ProductVersion.Split('+')[0]
    $file = Join-Path (Split-Path $out) "OvertonePilot-$version-win-x64.zip"
    $stage = Join-Path (Split-Path $out) 'zip'
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory $stage | Out-Null
    Copy-Item $out (Join-Path $stage 'Overtone Pilot') -Recurse
    if (Test-Path $file) { Remove-Item $file }
    & "$env:SystemRoot\System32\tar.exe" -a -c -f $file -C $stage 'Overtone Pilot'
    if ($LASTEXITCODE) { throw 'ZIP olusturulamadi' }
    Remove-Item $stage -Recurse -Force
    Write-Host "ZIP: $file"
}
if ($Setup) { & (Join-Path $PSScriptRoot 'installer\build.ps1') -App $out -Out (Join-Path (Split-Path $out) 'OvertonePilot-Setup.exe') }
Write-Host "`nHazir: $exe"
