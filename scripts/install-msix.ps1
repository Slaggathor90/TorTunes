<#
Installs a downloaded TorTunes.msix (the optional installer route). The package is signed with a personal
certificate, which Windows only accepts after you trust it. This script trusts the certificate that came with the
download (TorTunes.cer) and installs the package. Run it from the folder holding both files:

  powershell -ExecutionPolicy Bypass -File install-msix.ps1

Windows asks for administrator permission once, to trust the certificate. Don't want that? Use the portable zip
instead: no certificate and no installer. Check that the .cer and .msix came from the same release page.
#>
$ErrorActionPreference = 'Stop'
$here = if ($PSScriptRoot) { $PSScriptRoot } else { Get-Location }
$msix = Join-Path $here 'TorTunes.msix'
$cer  = Join-Path $here 'TorTunes.cer'
if (-not (Test-Path $msix) -or -not (Test-Path $cer)) { throw "Put TorTunes.msix and TorTunes.cer next to this script." }

$cert = New-Object Security.Cryptography.X509Certificates.X509Certificate2 $cer
Write-Host "Certificate: $($cert.Subject)  (thumbprint $($cert.Thumbprint))"
$trusted = Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Thumbprint -eq $cert.Thumbprint
if (-not $trusted) {
    Write-Host "Trusting this certificate (Windows will ask for administrator permission)..."
    Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -Command Import-Certificate -FilePath '$cer' -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
}
Add-AppxPackage -Path $msix -ForceUpdateFromAnyVersion
Write-Host "TorTunes is installed. Find it in the Start menu. Your library and settings are kept on updates."
