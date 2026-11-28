# Builds the TorTunes MSIX installer into dist\.
#
#   powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1           # build only
#   powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -Install  # build, trust the certificate, install
#
# The package is signed with a personal certificate ("CN=TorTunes") created on first run in your user
# certificate store. Windows only installs MSIX packages whose certificate it trusts, so -Install adds that
# certificate to "Trusted People" on this PC (asks for administrator permission once).
param([switch]$Install)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')

# 1. Native dependencies
if (-not (Test-Path "tools\bass\bass.dll")) { & "$PSScriptRoot\get-native-deps.ps1" }
if (-not (Test-Path "tools\ffmpeg.exe")) {
    $ff = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source
    if (-not $ff) { throw "ffmpeg not found. Install it with: winget install Gyan.FFmpeg" }
    Copy-Item $ff "tools\ffmpeg.exe"
    Write-Host "Bundling ffmpeg from $ff"
}

# 2. Signing certificate
$cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq 'CN=TorTunes' -and $_.NotAfter -gt (Get-Date) -and $_.HasPrivateKey } | Select-Object -First 1
if (-not $cert) {
    Write-Host "Creating signing certificate CN=TorTunes"
    $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=TorTunes' -KeyUsage DigitalSignature -FriendlyName 'TorTunes package signing' `
        -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(10) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
}
New-Item -ItemType Directory -Force dist | Out-Null
Export-Certificate -Cert $cert -FilePath "dist\TorTunes.cer" | Out-Null

# 3. Build and sign the package
# Every build gets a higher package version (1.0.<day>.<minute>) so Windows accepts it as an update.
# The manifest in git stays at 1.0.0.0; it's only changed for the duration of the build.
$manifest = "src\TorTunes.App\Package.appxmanifest"
$original = [IO.File]::ReadAllText("$root\$manifest")
$now = Get-Date
$day = [int]($now.Date - [datetime]'2026-01-01').TotalDays
$minute = [int]$now.TimeOfDay.TotalMinutes
$version = "1.0.$day.$minute"
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
try {
    [IO.File]::WriteAllText("$root\$manifest", ($original -replace '(<Identity [^>]*Version=")[^"]+(")', "`${1}$version`${2}"))
    Write-Host "Package version $version"
    # -p:Version stamps the same number into the app itself, so Settings shows which package you're running.
    & $dotnet publish src\TorTunes.App -c Release -r win-x64 -nologo -p:Version=$version `
        -p:WindowsPackageType=MSIX -p:PackageCertificateThumbprint=$($cert.Thumbprint) -p:AppxPackageDir="$root\dist\\"
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
}
finally {
    [IO.File]::WriteAllText("$root\$manifest", $original)
}
$msix = Get-ChildItem dist -Recurse -Filter *.msix | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $msix) { throw "No .msix was produced." }
Copy-Item $msix.FullName "dist\TorTunes.msix" -Force
Write-Host "`nInstaller: $root\dist\TorTunes.msix"

# 4. Optional: trust the certificate and install
if ($Install) {
    $trusted = Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Thumbprint -eq $cert.Thumbprint
    if (-not $trusted) {
        Write-Host "Trusting the TorTunes certificate (Windows will ask for administrator permission)..."
        Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -Command Import-Certificate -FilePath '$root\dist\TorTunes.cer' -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
    }
    # Closes TorTunes if it's running, then updates it (your library and settings are kept).
    Add-AppxPackage -Path "dist\TorTunes.msix" -ForceUpdateFromAnyVersion -ForceApplicationShutdown
    Write-Host "TorTunes is installed. Find it in the Start menu."
}
