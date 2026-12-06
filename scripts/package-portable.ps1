<#
Builds the portable Windows download: a zip you unpack anywhere and run (TorTunes.exe). No installer, no certificate,
no administrator rights. Settings and the library database live in your user folder, as with the installer.

  powershell -ExecutionPolicy Bypass -File scripts\package-portable.ps1

Output: dist\TorTunes-<version>-win-x64.zip
ffmpeg is not included (it is fetched by the app's "Get ffmpeg" button once that exists; until then the app also
finds ffmpeg on PATH, e.g. winget install Gyan.FFmpeg). Pass -WithFfmpeg to include tools\ffmpeg.exe if you have it.
#>
param([switch]$WithFfmpeg)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }

if (-not (Test-Path "tools\bass\bass.dll")) { & "$PSScriptRoot\get-native-deps.ps1" }

$now = Get-Date
$version = "1.0.$([int]($now.Date - [datetime]'2026-01-01').TotalDays).$([int]$now.TimeOfDay.TotalMinutes)"
$out = Join-Path $root 'dist\portable\TorTunes'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null

& $dotnet publish src\TorTunes.App -c Release -r win-x64 -nologo -p:Version=$version -p:WindowsPackageType=None -o $out
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

if (-not $WithFfmpeg) { Remove-Item (Join-Path $out 'tools\ffmpeg.exe') -ErrorAction SilentlyContinue }
foreach ($f in 'README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
    if ((Test-Path $f) -and -not (Test-Path (Join-Path $out $f))) { Copy-Item $f $out }
}
Get-ChildItem $out -Filter *.pdb -Recurse | Remove-Item -Force

$zip = Join-Path $root "dist\TorTunes-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path $out -DestinationPath $zip -CompressionLevel Optimal
"{0}`n{1:N0} MB, version {2}. Unzip anywhere and run TorTunes\TorTunes.exe." -f $zip, ((Get-Item $zip).Length / 1MB), $version
