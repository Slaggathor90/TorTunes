# Makes every app icon (window, taskbar, Start menu, installer) from the artwork in branding\.
# The big PNG is scaled down for the app assets. For the .ico, the hand-made small sizes
# (tortunes-16.png, -24, -32 …) are used where they exist, so tiny icons stay crisp.
#
#   powershell -ExecutionPolicy Bypass -File scripts\make-icons.ps1
param([string]$Source = "branding\tortunes-1024.png")
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$assets = "$root\src\TorTunes.App\Assets"
$branding = "$root\branding"
$src = [System.Drawing.Image]::FromFile((Resolve-Path (Join-Path $root $Source)))

function New-Canvas([int]$w, [int]$h) {
    $b = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    return $b, $g
}

# Draws the icon into a w×h transparent image, `size` px across, centred.
function Save-Icon([string]$name, [int]$w, [int]$h, [int]$size) {
    $b, $g = New-Canvas $w $h
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.DrawImage($src, [single](($w - $size) / 2), [single](($h - $size) / 2), [single]$size, [single]$size)
    $g.Dispose()
    if ($name) { $b.Save("$assets\$name", [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); "  $name" }
    else { return $b }
}

Write-Host "Writing icons to $assets"
Save-Icon "icon256.png" 256 256 256
Save-Icon "Square150x150Logo.png" 150 150 120
Save-Icon "Square44x44Logo.png" 44 44 44
Save-Icon "Square44x44Logo.targetsize-44_altform-unplated.png" 44 44 44
Save-Icon "StoreLogo.png" 50 50 50
Save-Icon "Wide310x150Logo.png" 310 150 120
Save-Icon "SplashScreen.png" 620 300 240

# TorTunes.ico with the sizes Windows asks for (each stored as PNG).
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = foreach ($n in $sizes) {
    $hand = "$branding\tortunes-$n.png"
    if (Test-Path $hand) { , [IO.File]::ReadAllBytes($hand); continue }
    $b = Save-Icon $null $n $n $n
    $ms = New-Object System.IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    , $ms.ToArray()
}
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $n = $sizes[$i]; $d = if ($n -ge 256) { 0 } else { $n }
    $bw.Write([byte]$d); $bw.Write([byte]$d); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Flush()
[IO.File]::WriteAllBytes("$assets\TorTunes.ico", $out.ToArray())
"  TorTunes.ico"
$src.Dispose()
