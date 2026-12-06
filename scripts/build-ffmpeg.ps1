<#
Builds TorTunes' own LGPL ffmpeg on Windows using MSYS2 (UCRT64). Needs MSYS2 in C:\msys64 (winget install MSYS2.MSYS2)
with the toolchain and libraries; this script installs what's missing, then runs scripts\build-ffmpeg.sh.

  powershell -ExecutionPolicy Bypass -File scripts\build-ffmpeg.ps1 [-Version 9.1]

Output: dist\ffmpeg\ffmpeg.exe (+ BUILD-INFO.txt, LICENSES\, the source tarball).
#>
param([string]$Version = '9.1', [string]$Msys = 'C:\msys64')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$bash = Join-Path $Msys 'usr\bin\bash.exe'
if (-not (Test-Path $bash)) { throw "MSYS2 not found at $Msys. Install it with: winget install MSYS2.MSYS2" }
$env:MSYSTEM = 'UCRT64'
$env:CHERE_INVOKING = '1'
$p = 'mingw-w64-ucrt-x86_64'
$pkgs = 'gcc nasm pkgconf make libsoxr lame opus libvorbis libogg speex twolame libopenmpt libmodplug libgme opencore-amr vo-amrwbenc codec2 libbs2b chromaprint zlib bzip2 xz libiconv' -split ' ' | ForEach-Object { "$p-$_" }
& $bash -lc "pacman -S --noconfirm --needed $($pkgs -join ' ') make diffutils tar xz"
if ($LASTEXITCODE -ne 0) { throw 'Installing the build packages failed.' }
$unix = ($root -replace '\\', '/') -replace '^([A-Za-z]):', { '/' + $_.Groups[1].Value.ToLower() }
& $bash -lc "cd '$unix' && scripts/build-ffmpeg.sh $Version"
if ($LASTEXITCODE -ne 0) { throw 'The ffmpeg build failed.' }
