# Downloads the native audio libraries TorTunes needs into tools\ (not committed to git).
#   BASS (un4seen.com) - playback engine. Free for non-commercial use.
# ffmpeg is found on PATH (winget install Gyan.FFmpeg) or can be copied to tools\ffmpeg.exe.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dest = Join-Path $root 'tools\bass'
New-Item -ItemType Directory -Force $dest | Out-Null
$tmp = Join-Path ([IO.Path]::GetTempPath()) "tortunes-deps-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force $tmp | Out-Null
$libs = @{
    'bass24.zip'       = 'bass.dll'
    'bassflac24.zip'   = 'bassflac.dll'
    'bassopus24.zip'   = 'bassopus.dll'
    'bassmix24.zip'    = 'bassmix.dll'
    'basswasapi24.zip' = 'basswasapi.dll'
}
foreach ($zip in $libs.Keys) {
    $file = Join-Path $tmp $zip
    Write-Host "Downloading $zip"
    Invoke-WebRequest "https://www.un4seen.com/files/$zip" -OutFile $file -UseBasicParsing
    $out = Join-Path $tmp ($zip -replace '\.zip$', '')
    Expand-Archive $file $out -Force
    $dll = Get-ChildItem $out -Recurse -Filter $libs[$zip] | Where-Object { $_.Directory.Name -eq 'x64' } | Select-Object -First 1
    if (-not $dll) { throw "x64 $($libs[$zip]) not found in $zip" }
    Copy-Item $dll.FullName $dest -Force
}
Remove-Item $tmp -Recurse -Force
Write-Host "BASS libraries installed in $dest"
Get-ChildItem $dest | ForEach-Object { "  $($_.Name)" }
