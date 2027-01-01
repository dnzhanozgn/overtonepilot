# Kurulum dosyasını gerçekten dener: kurar, üstüne günceller, kaldırır ve geride ne kaldığına bakar.
#   .\installer\test.ps1 -Setup publish\OvertonePilot-Setup.exe [-Open <kurulan paketi bir kez açan olcum aracı>]
# Bu hesapta Pilot zaten kuruluysa başlamaz.
param([Parameter(Mandatory)][string]$Setup, [string]$Open)
$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path $Setup).Path
$dir = Join-Path $env:LOCALAPPDATA 'Programs\Overtone Pilot'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\OvertonePilot'
$start = Join-Path ([Environment]::GetFolderPath('Programs')) 'Overtone Pilot.lnk'
if ((Test-Path $dir) -or (Test-Path $key)) { throw "Zaten kurulu: $dir" }
function Check([bool]$ok, [string]$what) { if (-not $ok) { throw "OLMADI: $what" }; Write-Host "tamam: $what" }
function Run([string]$exe, [string]$arguments) { $p = Start-Process $exe $arguments -PassThru -Wait; $p.ExitCode }

# Kullanıcının gerçek Live klasörüne dokunulmasın: kaldırma yalnız buradaki sahte klasörü temizler.
$data = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "overtone-veri-$PID")
$live = New-Item -ItemType Directory (Join-Path $data.FullName 'User Library\Remote Scripts\OvertonePilot')
'__init__.py', 'core.py', 'tenant.py', 'ableton_mcp.py', 'LICENSE-AbletonMCP.txt' | ForEach-Object { Set-Content (Join-Path $live.FullName $_) 'x' }
[IO.File]::WriteAllText("$($data.FullName)\live-folders.txt", $live.FullName)
$env:OVERTONE_PILOT_DATA = $data.FullName

$clock = [Diagnostics.Stopwatch]::StartNew()
Check ((Run $Setup '/S') -eq 0) 'kurulum'
Write-Host "kurulum $([math]::Round($clock.Elapsed.TotalSeconds, 1)) sn"
$list = Get-Content "$dir\installed-files.txt" -Encoding UTF8
Check (@($list | Where-Object { -not (Test-Path -LiteralPath (Join-Path $dir $_)) }).Count -eq 0) "listedeki $($list.Count) dosyanın hepsi yerinde"
Check (@(Get-ChildItem $dir -Recurse -File).Count -eq $list.Count) 'listede olmayan dosya yok'
$entry = Get-ItemProperty $key
Check ($entry.DisplayVersion -eq (Get-Item "$dir\OvertonePilot.exe").VersionInfo.ProductVersion.Split('+')[0]) "Uygulamalar listesinde $($entry.DisplayVersion)"
Check ((New-Object -ComObject WScript.Shell).CreateShortcut($start).TargetPath -eq "$dir\OvertonePilot.exe") "Başlat menüsü kısayolu"
& "$dir\live\python.exe" -B (Join-Path $PSScriptRoot '..\live\test.py') | Out-Host
Check (-not $LASTEXITCODE) 'Live sunucusu kurulan klasörden çalışıyor'
Check (@(Get-ChildItem $dir -Recurse -File).Count -eq $list.Count) 'sunucu kurulum klasörüne dosya yazmadı'
if ($Open) {
    $empty = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "overtone-bos-$PID")
    $said = & $Open kayit $empty.FullName $dir; $said | Out-Host
    Check (-not ($LASTEXITCODE -or ($said -match 'HATA|GUNLUK'))) 'kurulan Pilot açılıyor'
    # Açık Pilot'un dosyaları değiştirilmez. Bu Pilot'u deneme açar, yalnız onu kapatır.
    $env:OVERTONE_PILOT_DATA = $empty.FullName
    $pilot = Start-Process "$dir\OvertonePilot.exe" -PassThru
    Start-Sleep 4
    Check (-not $pilot.HasExited) 'Pilot kısayoldaki dosyadan açık'
    # Ayrı kurulmuş bir AbletonMCP yoksa Pilot kendi getirdiği sunucuyu başlatır.
    if (-not (Test-Path "$env:USERPROFILE\ableton-mcp\venv\Scripts\mcp-server-ableton-live.exe")) {
        for ($i = 0; $i -lt 40 -and -not ($own = Get-Process python -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$dir\live\python.exe" }); $i++) { Start-Sleep -Milliseconds 500 }
        Check ([bool]$own) 'Pilot kendi Live sunucusunu başlattı'
    }
    Check ((Run $Setup '/S') -eq 2) 'Pilot açıkken kurulum beklemede kalır'
    Stop-Process -Id $pilot.Id; $pilot.WaitForExit()
    # Pilot zorla kapatıldı; sunucusu girişinin kapandığını görüp kendisi çıkar.
    for ($i = 0; $i -lt 40 -and (Get-Process python -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$dir\live\python.exe" }); $i++) { Start-Sleep -Milliseconds 250 }
    $env:OVERTONE_PILOT_DATA = $data.FullName
}

# Güncelleme: kullanıcının koyduğu dosya kalır, eski sürümün artığı gider, yarım kalan güncelleme toparlanır.
'benim' | Set-Content "$dir\benim notum.txt"
'eski' | Set-Content "$dir\eski.dll"; Add-Content "$dir\installed-files.txt" 'eski.dll'
Remove-Item "$dir\Anthropic.dll"
Check ((Run $Setup '/S') -eq 0) 'üstüne kurulum'
Check ((Test-Path "$dir\benim notum.txt") -and -not (Test-Path "$dir\eski.dll") -and (Test-Path "$dir\Anthropic.dll")) 'güncelleme yabancı dosyayı korur, eskiyi siler, eksiği tamamlar'
Check (-not (Test-Path "$dir.old") -and -not (Test-Path "$dir.new")) 'ara klasör kalmadı'
Rename-Item $dir 'Overtone Pilot.old'
Check ((Run $Setup '/S') -eq 0 -and (Test-Path "$dir\benim notum.txt") -and -not (Test-Path "$dir.old")) 'yarıda kalmış güncelleme toparlanır'

# Başkasının dolu klasörüne yazmaz.
$busy = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "overtone-dolu-$PID")
'x' | Set-Content "$busy\belge.txt"
Check ((Run $Setup "/S /D=`"$busy`"") -eq 1 -and @(Get-ChildItem $busy).Count -eq 1) 'dolu klasöre kurmaz'
Remove-Item $busy -Recurse

[void](Run "$dir\Uninstall.exe" '/S')
for ($i = 0; $i -lt 60 -and (Test-Path $key); $i++) { Start-Sleep -Milliseconds 500 }
Check (-not (Test-Path $key) -and -not (Test-Path $start)) 'kaldırma kaydı ve kısayolu siler'
Check ((@(Get-ChildItem $dir -Recurse).Name -join ',') -eq 'benim notum.txt') 'kaldırma yalnız kendi dosyalarını siler'
Remove-Item $dir -Recurse
for ($i = 0; $i -lt 20 -and (Test-Path $live.FullName); $i++) { Start-Sleep -Milliseconds 250 }
Check (-not (Test-Path $live.FullName) -and (Test-Path (Split-Path $live.FullName)) -and -not (Test-Path "$($data.FullName)\live-folders.txt")) "kaldırma Pilot'un Live'daki parçalarını da siler"
Remove-Item $data -Recurse; Remove-Item Env:OVERTONE_PILOT_DATA
Write-Host 'Kurulum denemesi geçti.'
