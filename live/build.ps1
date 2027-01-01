# Live sunucusunu (AbletonMCP ve taşınabilir Python) paketler. Kullanıcının ayrıca bir şey kurması gerekmez.
#   live\build.ps1 -Out <klasör>
# Yalnız packages.lock'taki dosyaları indirir ve özetlerini denetler. Bilgisayara bir şey kurmaz.
param([Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path $PSScriptRoot
$cache = (New-Item -ItemType Directory -Force (Join-Path $root 'artifacts\live-indir')).FullName
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
$site = (New-Item -ItemType Directory -Force (Join-Path $Out 'site-packages')).FullName

# Bu parçalar sunucuya gerekmiyor. pywin32'den yalnız süreç denetiminin kullandıkları alınır.
$skip = '^(pythonwin|adodbapi|isapi|win32com|win32comext)/|^pythoncom\.py$|^pywin32_system32/pythoncom|\.data/|\.chm$|/tests?/'
$win32 = '^win32/(_win32sysloader|win32api|win32job)\.pyd$|^win32/lib/(pywintypes|win32con|winerror)\.py$|^pywin32_system32/pywintypes312\.dll$|^pywin32-[^/]+\.dist-info/|^win32/[^/]*license[^/]*$'

foreach ($line in Get-Content (Join-Path $PSScriptRoot 'packages.lock') | Where-Object { $_ -and $_ -notlike '#*' }) {
    $hash, $url = $line -split '\s+', 2
    $file = Join-Path $cache (Split-Path $url -Leaf)
    if (-not (Test-Path $file)) { (New-Object Net.WebClient).DownloadFile($url, $file) }
    if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $hash) { Remove-Item $file; throw "Ozet tutmuyor: $(Split-Path $file -Leaf)" }
    $python = $file -like '*embed-amd64.zip'
    $pick = if ($file -like '*pywin32-*') { $win32 } else { '.' }
    $zip = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        foreach ($e in $zip.Entries) {
            if (-not $e.Name -or $e.FullName -match $skip -or $e.FullName -notmatch $pick) { continue }
            $to = [IO.Path]::GetFullPath((Join-Path $(if ($python) { $Out } else { $site }) $e.FullName))
            if (-not $to.StartsWith($Out + '\')) { throw "Beklenmeyen yol: $($e.FullName)" }
            [void][IO.Directory]::CreateDirectory((Split-Path $to))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $to, $true)
        }
    } finally { $zip.Dispose() }
}
Copy-Item (Join-Path $PSScriptRoot 'av.py') $site
# Python yalnız bu klasörlere bakar; bilgisayardaki başka bir Python kurulumuna ya da ayarına karışmaz.
[IO.File]::WriteAllLines((Join-Path $Out 'python312._pth'), @('python312.zip', '.', 'site-packages', 'site-packages\win32', 'site-packages\win32\lib'))
Remove-Item (Join-Path $Out 'pythonw.exe'), (Join-Path $Out 'python.cat')

# Önceden derlenir: ilk açılış hızlı olur ve kurulum klasörüne sonradan dosya yazılmaz.
$exe = Join-Path $Out 'python.exe'
& $exe -B -m compileall -q --invalidation-mode unchecked-hash $site
if ($LASTEXITCODE) { throw 'Python dosyalari derlenemedi' }
& $exe -B (Join-Path $PSScriptRoot 'test.py')
if ($LASTEXITCODE) { throw 'Live sunucusu denemesi basarisiz' }
