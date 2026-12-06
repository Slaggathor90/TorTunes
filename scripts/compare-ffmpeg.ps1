<#
Quality check before switching to TorTunes' own ffmpeg build (DISTRIBUTION.md, "No effect on quality is a test").
Runs the same inputs through a reference ffmpeg and a candidate with the exact arguments the app uses, and compares:
  1. conversion (soxr, triangular dither, FLAC): the decoded PCM of the outputs must be bit-identical
  2. decoding of every source format (lossless and lossy): decoded PCM identical
  3. AcoustID fingerprints identical
  4. waveform data (mono 16-bit PCM) identical

  powershell -ExecutionPolicy Bypass -File scripts\compare-ffmpeg.ps1 [-Reference tools\ffmpeg.exe] [-Candidate dist\ffmpeg\ffmpeg.exe]
Exit code 0 only if everything matches. Uses a temp folder; touches nothing else.
#>
param(
    [string]$Reference = 'tools\ffmpeg.exe',
    [string]$Candidate = 'dist\ffmpeg\ffmpeg.exe'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$ref = Join-Path $root $Reference; $cand = Join-Path $root $Candidate
foreach ($f in $ref, $cand) { if (-not (Test-Path $f)) { throw "Not found: $f" } }
$tmp = Join-Path $env:TEMP "tortunes-ffcompare-$(Get-Random)"
New-Item -ItemType Directory $tmp | Out-Null
$script:fail = 0; $script:count = 0

function Run($exe, $argString) {
    $psi = New-Object Diagnostics.ProcessStartInfo $exe, $argString
    $psi.UseShellExecute = $false; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.CreateNoWindow = $true
    $p = [Diagnostics.Process]::Start($psi)
    $o = $p.StandardOutput.ReadToEndAsync(); $e = $p.StandardError.ReadToEndAsync(); $p.WaitForExit()
    [pscustomobject]@{ Code = $p.ExitCode; Out = $o.Result.Trim(); Err = $e.Result.Trim() }
}
function Check($name, $a, $b) {
    $script:count++
    if ($a.Code -ne 0 -or $b.Code -ne 0) { $script:fail++; "FAIL  $name  (ffmpeg error: ref='$($a.Err)' cand='$($b.Err)')"; return }
    if ($a.Out -eq $b.Out) { "ok    $name" } else { $script:fail++; "FAIL  $name`n      ref  $($a.Out)`n      cand $($b.Out)" }
}
function Md5($exe, $file, $extra = '') { Run $exe "-hide_banner -nostdin -loglevel error -i `"$file`" -map 0:a:0 $extra -f md5 -" }

# --- inputs (made with the reference build; pink noise plus a tone so there is something to dither) ---
$inputs = @()
function Make($name, $rate, $fmt, $codecArgs) {
    $path = Join-Path $tmp $name
    $lav = "anoisesrc=d=6:c=pink:r=${rate}:a=0.25:seed=7 [n]; sine=f=997:d=6:r=${rate}:b=4 [s]; [n][s] amix=inputs=2:normalize=0"
    $r = Run $ref "-hide_banner -nostdin -loglevel error -y -f lavfi -i `"$lav`" -sample_fmt $fmt $codecArgs `"$path`""
    if ($r.Code -ne 0) { throw "Could not make $name : $($r.Err)" }
    $script:inputs += $path
}
Make 'f24_44.flac'  44100  s32 '-c:a flac -bits_per_raw_sample 24'
Make 'f24_48.flac'  48000  s32 '-c:a flac -bits_per_raw_sample 24'
Make 'f24_88.flac'  88200  s32 '-c:a flac -bits_per_raw_sample 24'
Make 'f24_96.flac'  96000  s32 '-c:a flac -bits_per_raw_sample 24'
Make 'f24_176.flac' 176400 s32 '-c:a flac -bits_per_raw_sample 24'
Make 'f24_192.flac' 192000 s32 '-c:a flac -bits_per_raw_sample 24'
Make 'f16_96.flac'  96000  s16 '-c:a flac'
Make 'f16_44.flac'  44100  s16 '-c:a flac'
Make 'w24_96.wav'   96000  s32 '-c:a pcm_s24le'
Make 'w32_48.wav'   48000  s32 '-c:a pcm_s32le'
Make 'a24_96.aiff'  96000  s32 '-c:a pcm_s24be'
Make 'alac24_96.m4a' 96000 s32 '-c:a alac -bits_per_raw_sample 24'
Make 'aac_44.m4a'   44100  fltp '-c:a aac -b:a 192k'
Make 'mp3_44.mp3'   44100  s16p '-c:a libmp3lame -b:a 192k'
Make 'ogg_44.ogg'   44100  fltp '-c:a libvorbis -q:a 5'
Make 'opus_48.opus' 48000  s16  '-c:a libopus -b:a 128k'
# Some lossy inputs need encoders the reference has; if the candidate lacks the decoder the decode check fails, as it should.

"Reference: $(( Run $ref '-version').Out.Split("`n")[0])"
"Candidate: $(( Run $cand '-version').Out.Split("`n")[0])"
""
"== 1. Conversion (the app's exact arguments): decoded PCM of the output"
$targets = @(@(16, 44100), @(16, 48000), @(24, 48000), @(24, 96000))
foreach ($in in $inputs) {
    foreach ($t in $targets) {
        $bits = $t[0]; $rate = $t[1]
        $fmt = if ($bits -le 16) { 's16' } else { 's32' }
        $raw = if ($bits -gt 16) { "-bits_per_raw_sample $bits " } else { '' }
        $mk = { param($exe, $out)
            "-hide_banner -nostdin -loglevel error -y -i `"$in`" -map 0:a:0 -vn -sn -dn -map_metadata -1 -map_chapters -1 -af `"aresample=resampler=soxr:precision=28:dither_method=triangular:osr=$rate`" -sample_fmt $fmt $raw-c:a flac -compression_level 5 `"$out`"" }
        $oa = Join-Path $tmp 'ref_out.flac'; $ob = Join-Path $tmp 'cand_out.flac'
        $ra = Run $ref (& $mk $ref $oa); $rb = Run $cand (& $mk $cand $ob)
        if ($ra.Code -ne 0 -or $rb.Code -ne 0) { $script:count++; $script:fail++; "FAIL  convert $(Split-Path $in -Leaf) -> $bits/$rate (ffmpeg error ref='$($ra.Err)' cand='$($rb.Err)')"; continue }
        # Decode both outputs with the SAME (reference) ffmpeg so only the conversion differs.
        Check "convert $(Split-Path $in -Leaf) -> $bits/$rate" (Md5 $ref $oa) (Md5 $ref $ob)
    }
}
""
"== 2. Decoding every source format"
foreach ($in in $inputs) { Check "decode $(Split-Path $in -Leaf)" (Md5 $ref $in) (Md5 $cand $in) }
""
"== 3. AcoustID fingerprints"
foreach ($in in $inputs) {
    $fp = "-hide_banner -nostdin -v error -i `"$in`" -t 120 -vn -ac 2 -f chromaprint -algorithm 1 -fp_format base64 -"
    Check "fingerprint $(Split-Path $in -Leaf)" (Run $ref $fp) (Run $cand $fp)
}
""
"== 4. Waveform data"
foreach ($in in $inputs) {
    $wf = "-hide_banner -nostdin -loglevel error -i `"$in`" -map 0:a:0 -vn -ac 1 -ar 100 -f s16le -acodec pcm_s16le -f md5 -"
    Check "waveform $(Split-Path $in -Leaf)" (Run $ref $wf) (Run $cand $wf)
}
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
""
if ($script:fail -eq 0) { "ALL $($script:count) CHECKS MATCH"; exit 0 } else { "$($script:fail) of $($script:count) CHECKS DIFFER"; exit 1 }
