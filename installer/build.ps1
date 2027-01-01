# Kurulum EXE'sini üretir. Paket klasörünü alır, Windows'la gelen .NET Framework derleyicisini kullanır; indirme yapmaz.
#   .\installer\build.ps1 -App publish\win-x64 -Out publish\OvertonePilot-Setup.exe
param([Parameter(Mandatory)][string]$App, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$App = (Resolve-Path $App).Path
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
$framework = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
if (-not (Test-Path $csc)) { throw '.NET Framework 4 derleyicisi yok' }
$version = (Get-Item (Join-Path $App 'OvertonePilot.exe')).VersionInfo.ProductVersion.Split('+')[0]

$work = Join-Path ([IO.Path]::GetTempPath()) "overtone-setup-$PID"
New-Item -ItemType Directory -Force (Join-Path $work 'payload') | Out-Null
try {
    "[assembly: System.Reflection.AssemblyVersion(`"$version`")] [assembly: System.Reflection.AssemblyFileVersion(`"$version`")] [assembly: System.Reflection.AssemblyInformationalVersion(`"$version`")]" | Set-Content (Join-Path $work 'Version.cs') -Encoding UTF8
    # csc'nin yolu boşluk ve Türkçe harf içerebilir; bu yüzden seçenekler ayrı dizi olarak gider.
    $common = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001', '/warnaserror+',
        "/win32icon:$root\assets\Overtone-Pilot.ico", "/win32manifest:$PSScriptRoot\setup.manifest",
        "/resource:$PSScriptRoot\Setup.xaml,Setup.xaml", "/resource:$PSScriptRoot\strings.txt,strings.txt", "/resource:$PSScriptRoot\logo.png,logo.png",
        "/lib:$framework\WPF", '/r:PresentationFramework.dll', '/r:PresentationCore.dll', '/r:WindowsBase.dll', '/r:System.Xaml.dll', '/r:System.IO.Compression.dll')
    $sources = @("$PSScriptRoot\Setup.cs", "$work\Version.cs")

    Copy-Item "$App\*" (Join-Path $work 'payload') -Recurse
    & $csc @common '/define:UNINSTALL' "/out:$work\payload\Uninstall.exe" @sources
    if ($LASTEXITCODE) { throw 'Uninstall.exe derlenemedi' }

    Push-Location (Join-Path $work 'payload')
    try { & "$env:SystemRoot\System32\tar.exe" -a -c -f "$work\payload.zip" *; if ($LASTEXITCODE) { throw 'Paket sikistirilamadi' } } finally { Pop-Location }
    (Get-FileHash "$work\payload.zip" -Algorithm SHA256).Hash | Set-Content "$work\payload.sha256" -Encoding ASCII
    & $csc @common "/resource:$work\payload.zip,payload.zip" "/resource:$work\payload.sha256,payload.sha256" "/out:$Out" @sources
    if ($LASTEXITCODE) { throw 'Kurulum derlenemedi' }
}
finally { Remove-Item $work -Recurse -Force }
Write-Host "Kurulum: $Out ($([math]::Round((Get-Item $Out).Length / 1MB)) MB)"
