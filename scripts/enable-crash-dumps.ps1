# Makes Windows keep a crash dump whenever TorTunes.exe crashes hard (the kind that leaves nothing in errors.log).
# Run once, as administrator:  powershell -ExecutionPolicy Bypass -File scripts\enable-crash-dumps.ps1
# Dumps go to %LOCALAPPDATA%\TorTunes\crashdumps (the newest 3 are kept, each a few hundred MB).
# To turn it off again:        powershell -ExecutionPolicy Bypass -File scripts\enable-crash-dumps.ps1 -Off
param([switch]$Off)

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "Run this from an administrator PowerShell (it writes to HKEY_LOCAL_MACHINE)."; exit 1
}

$key = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\TorTunes.exe'
if ($Off) {
    Remove-Item $key -ErrorAction SilentlyContinue
    Write-Host "Crash dumps for TorTunes are off."; exit 0
}

$folder = Join-Path $env:LOCALAPPDATA 'TorTunes\crashdumps'
New-Item -ItemType Directory -Force $folder | Out-Null
New-Item -Path $key -Force | Out-Null
New-ItemProperty -Path $key -Name DumpFolder -Value $folder -PropertyType ExpandString -Force | Out-Null
New-ItemProperty -Path $key -Name DumpType -Value 2 -PropertyType DWord -Force | Out-Null   # 2 = full dump
New-ItemProperty -Path $key -Name DumpCount -Value 3 -PropertyType DWord -Force | Out-Null
Write-Host "Crash dumps for TorTunes are on. They'll be saved in $folder"
