# Generates a small fake music library (sine tones with tags and covers) for testing TorTunes
# without touching real music. Usage: scripts\make-sample-library.ps1 -Out C:\Temp\SampleMusic
param([Parameter(Mandatory)] [string] $Out)
$ErrorActionPreference = 'Stop'
$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')

$albums = @(
    @{ Artist='Aurora Lane';     Album='Northern Lights'; Year=2019; Genre='Pop';        Color='0x3b6ea8'; Kind='flac'; Bits=24; Rate=96000;  Tracks=@('Polar Day','Glass Harbour','Snowline','Ferry at Dawn') },
    @{ Artist='The Fjord Kings'; Album='Saltwater';       Year=2015; Genre='Rock';       Color='0xa83b3b'; Kind='flac'; Bits=16; Rate=44100;  Tracks=@('Riptide','Old Pier','Lighthouse') },
    @{ Artist='Mina Voss';       Album='Late Trains';     Year=2021; Genre='Jazz';       Color='0x3ba86e'; Kind='mp3';  Bits=16; Rate=44100;  Tracks=@('Platform 9','Night Coach','Terminus') },
    @{ Artist='Static Garden';   Album='Low Orbit';       Year=2023; Genre='Electronic'; Color='0x8a3ba8'; Kind='m4a';  Bits=16; Rate=48000;  Tracks=@('Apogee','Telemetry','Burn') },
    @{ Artist='Aurora Lane';     Album='First Frost';     Year=2016; Genre='Pop';        Color='0xa8903b'; Kind='flac'; Bits=24; Rate=192000; Tracks=@('Thin Ice','Breath Clouds') }
)
$i = 0
foreach ($a in $albums) {
    $dir = Join-Path $Out (Join-Path $a.Artist "$($a.Album)")
    New-Item -ItemType Directory -Force $dir | Out-Null
    $cover = Join-Path $dir 'cover-src.jpg'
    ffmpeg -hide_banner -loglevel error -y -f lavfi -i "color=c=$($a.Color):s=600x600" -frames:v 1 $cover
    $n = 0
    foreach ($t in $a.Tracks) {
        $n++; $i++
        $ext = if ($a.Kind -eq 'm4a') { 'm4a' } else { $a.Kind }
        $file = Join-Path $dir ('{0:00} - {1}.{2}' -f $n, $t, $ext)
        $codec = switch ($a.Kind) {
            'flac' { if ($a.Bits -gt 16) { '-c:a flac -sample_fmt s32 -bits_per_raw_sample 24' } else { '-c:a flac -sample_fmt s16' } }
            'mp3'  { '-c:a libmp3lame -b:a 192k' }
            'm4a'  { '-c:a aac -b:a 192k' }
        }
        $freq = 220 + 40 * $i
        $args = "-hide_banner -loglevel error -y -f lavfi -i sine=frequency=$($freq):duration=$(20 + $n * 7):sample_rate=$($a.Rate) -i `"$cover`" -map 0:a -map 1:v -c:v mjpeg -disposition:v attached_pic -ac 2 $codec " +
                "-metadata title=`"$t`" -metadata artist=`"$($a.Artist)`" -metadata album_artist=`"$($a.Artist)`" -metadata album=`"$($a.Album)`" " +
                "-metadata date=$($a.Year) -metadata genre=$($a.Genre) -metadata track=$n/$($a.Tracks.Count) `"$file`""
        Start-Process ffmpeg -ArgumentList $args -NoNewWindow -Wait
    }
    Remove-Item $cover
}
Write-Host "Sample library written to $Out"
