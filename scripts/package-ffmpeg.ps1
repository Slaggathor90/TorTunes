<#
Packages the ffmpeg built by build-ffmpeg.ps1 for a GitHub Release:
  dist\ffmpeg-release\ffmpeg-<version>-win-x64.zip   what the app's "Get ffmpeg" button downloads (ffmpeg.exe, licence texts, build info)
  dist\ffmpeg-release\ffmpeg-<version>.tar.xz        the exact source (the LGPL asks us to offer it)
  dist\ffmpeg-release\SHA256SUMS.txt                 checksums; the zip's value goes into FfmpegRelease.Current (src\TorTunes.Core\Audio\FfmpegInstaller.cs)
Attach all three to a Release of the TorTunes repository, then set FfmpegRelease.Current to that zip's URL and checksum.
#>
param([string]$Version = '9.1')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$src = Join-Path $root 'dist\ffmpeg'
if (-not (Test-Path "$src\ffmpeg.exe")) { throw 'Run scripts\build-ffmpeg.ps1 first.' }
$out = Join-Path $root 'dist\ffmpeg-release'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null
$stage = Join-Path $out 'stage'
New-Item -ItemType Directory $stage | Out-Null
Copy-Item "$src\ffmpeg.exe", "$src\BUILD-INFO.txt" $stage
Copy-Item "$src\LICENSES" $stage -Recurse
Set-Content "$stage\README.txt" "TorTunes' own ffmpeg $Version (LGPL v3). Source and exact build settings: BUILD-INFO.txt and the source archive in the same release. Licence texts: LICENSES\." -Encoding utf8
$zip = Join-Path $out "ffmpeg-$Version-win-x64.zip"
Compress-Archive -Path "$stage\*" -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $stage -Recurse -Force
Copy-Item "$src\ffmpeg-$Version.tar.xz" $out
$sums = Get-ChildItem $out -File | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }
Set-Content (Join-Path $out 'SHA256SUMS.txt') $sums -Encoding ascii
$sums
