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

$clock = [Diagnostics.Stopwatch]::StartNew()
Check ((Run $Setup '/S') -eq 0) 'kurulum'
Write-Host "kurulum $([math]::Round($clock.Elapsed.TotalSeconds, 1)) sn"
$list = Get-Content "$dir\installed-files.txt" -Encoding UTF8
Check (@($list | Where-Object { -not (Test-Path -LiteralPath (Join-Path $dir $_)) }).Count -eq 0) "listedeki $($list.Count) dosyanın hepsi yerinde"
Check (@(Get-ChildItem $dir -Recurse -File).Count -eq $list.Count) 'listede olmayan dosya yok'
$entry = Get-ItemProperty $key
Check ($entry.DisplayVersion -eq (Get-Item "$dir\OvertonePilot.exe").VersionInfo.ProductVersion.Split('+')[0]) "Uygulamalar listesinde $($entry.DisplayVersion)"
Check ((New-Object -ComObject WScript.Shell).CreateShortcut($start).TargetPath -eq "$dir\OvertonePilot.exe") "Başlat menüsü kısayolu"
if ($Open) {
    $empty = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "overtone-bos-$PID")
    $said = & $Open kayit $empty.FullName $dir; $said | Out-Host
    Check (-not ($LASTEXITCODE -or ($said -match 'HATA|GUNLUK'))) 'kurulan Pilot açılıyor'
    # Açık Pilot'un dosyaları değiştirilmez. Bu Pilot'u deneme açar, yalnız onu kapatır.
    $env:OVERTONE_PILOT_DATA = $empty.FullName
    $pilot = Start-Process "$dir\OvertonePilot.exe" -PassThru
    Start-Sleep 4
    Check (-not $pilot.HasExited) 'Pilot kısayoldaki dosyadan açık'
    Check ((Run $Setup '/S') -eq 2) 'Pilot açıkken kurulum beklemede kalır'
    Stop-Process -Id $pilot.Id; $pilot.WaitForExit(); Remove-Item Env:OVERTONE_PILOT_DATA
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
Write-Host 'Kurulum denemesi geçti.'
