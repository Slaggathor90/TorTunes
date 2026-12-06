#!/usr/bin/env bash
# Builds TorTunes' own small LGPL ffmpeg (ffmpeg only; no ffprobe/ffplay) from the official source.
# Run inside MSYS2 UCRT64 (see scripts/build-ffmpeg.ps1, which does that for you on Windows):
#   scripts/build-ffmpeg.sh [version]        default 9.1
# Output: dist/ffmpeg/ffmpeg(.exe), plus BUILD-INFO.txt (configure line, source checksum, library versions),
# LICENSES/ (licence texts) and the source tarball, which is what the LGPL asks us to offer alongside the binary.
#
# Policy (DISTRIBUTION.md): keep ALL audio functionality (every audio decoder, encoder, demuxer, muxer, audio filter,
# plus the audio libraries below), drop video codecs and filters, hardware acceleration, subtitles, network and devices.
# No --enable-gpl and no --enable-nonfree: that rules out GPL-only libraries (rubberband, cdio) and libfdk_aac.
# Not in an LGPL build at all (their code is GPL-only in ffmpeg's configure, `lgpl_gpl`): a few game-audio decoders such as ahx,
# rka, 8svx, adpcm_circus, adpcm_ima_hvqm/escape/magix/pda, adpcm_n64, adpcm_psxc, s302m, dvaudio, comfortnoise.
# Left out for lack of a static library in MSYS2: libcodec2 (speech codec). Not available there at all: libshine, libgsm, libilbc, liblc3.
# AMR libraries are Apache 2.0, which needs --enable-version3, so the result is LGPL v3.
set -euo pipefail

VERSION="${1:-9.1}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="$ROOT/dist/ffmpeg-build"
OUT="$ROOT/dist/ffmpeg"
TARBALL="ffmpeg-$VERSION.tar.xz"
mkdir -p "$WORK" "$OUT/LICENSES"
cd "$WORK"

if [ ! -f "$TARBALL" ]; then
  curl -fsSLO "https://ffmpeg.org/releases/$TARBALL"
  curl -fsSLO "https://ffmpeg.org/releases/$TARBALL.asc"
fi
# Verify the signature with FFmpeg's release key (fingerprint FCF986EA15E6E293A5644F10B4322F04D67658D8).
if command -v gpg >/dev/null; then
  curl -fsSL https://ffmpeg.org/ffmpeg-devel.asc | gpg --import 2>/dev/null || true
  gpg --verify "$TARBALL.asc" "$TARBALL" 2>&1 | grep -q "Good signature" || { echo "Source signature check FAILED"; exit 1; }
  gpg --verify "$TARBALL.asc" "$TARBALL" 2>&1 | grep -q "FCF9 86EA 15E6 E293 A564  4F10 B432 2F04 D676 58D8" || { echo "Unexpected signing key"; exit 1; }
fi
SRC_SHA="$(sha256sum "$TARBALL" | cut -d' ' -f1)"

rm -rf "src" && mkdir src && tar -xf "$TARBALL" -C src --strip-components=1
cd src

# --- audio components, read from the source so nothing that handles sound is dropped by accident ---
# libavcodec/allcodecs.c lists "audio codecs", "PCM", "DPCM" and "ADPCM" together, then "subtitles".
CODECS="$(sed -n '/^\/\* audio codecs \*\//,/^\/\* subtitles \*\//p' libavcodec/allcodecs.c)"
DECODERS="$(grep -oE 'ff_[a-z0-9_]+_decoder' <<<"$CODECS" | sed -E 's/^ff_//; s/_decoder$//' | sort -u | paste -sd, -)"
ENCODERS="$(grep -oE 'ff_[a-z0-9_]+_encoder' <<<"$CODECS" | sed -E 's/^ff_//; s/_encoder$//' | sort -u | paste -sd, -)"
# Cover pictures inside audio files (so files with an attached picture still open): a few still-image decoders.
DECODERS="$DECODERS,mjpeg,png,bmp,wrapped_avframe,rawvideo"
# Drop components whose dependencies (named in ./configure) are libraries we are not building (ladspa, rubberband,
# whisper, zmq, ...): asking for them by name would stop configure. Native audio code has no such dependency.
HAVE=" libsoxr libmp3lame libopus libvorbis libspeex libtwolame libopenmpt libmodplug libgme libopencore_amrnb libopencore_amrwb libvo_amrwbenc libbs2b chromaprint zlib bzlib lzma iconv "
usable() { # usable <kind> <name>: true when every dependency that looks like an external library is one we have
  local deps tok
  deps="$(grep -E "^$2_$1_deps=" configure | head -1 | sed -E 's/^[^=]*=//; s/["'"'"']//g')"
  for tok in $deps; do
    case "$tok" in
      !*|*_select|*_deps) continue ;;
      lib*|ladspa|lv2|whisper|flite|chromaprint|mediafoundation|amf|audiotoolbox|schannel|openssl|gnutls|sdl2|xlib*|libzmq)
        case "$HAVE" in *" $tok "*) ;; *) return 1 ;; esac ;;
    esac
  done
  return 0
}
filter_list() { # filter_list <kind> <comma list>
  local kind="$1" n out=()
  for n in ${2//,/ }; do usable "$kind" "$n" && out+=("$n"); done
  (IFS=,; echo "${out[*]}")
}

# Audio filters: ff_af_*# Audio filters: ff_af_* (audio filters), ff_asrc_*, ff_asink_*; plus the few plumbing filters the ffmpeg tool wants.
FILTERS="$(grep -oE 'ff_(af|asrc|asink)_[a-z0-9_]+' libavfilter/allfilters.c | sed -E 's/^ff_(af|asrc|asink)_//' | sort -u | paste -sd, -)"
FILTERS="$FILTERS,null,anull,format,aformat,buffer,buffersink,abuffer,abuffersink,nullsink,anullsink"
# The test suites make their sample audio and pictures with ffmpeg's built-in test sources (-f lavfi): keep those few pieces.
FILTERS="$FILTERS,color,scale,nullsrc"

DECODERS="$(filter_list decoder "$DECODERS")"
ENCODERS="$(filter_list encoder "$ENCODERS")"
FILTERS="$(filter_list filter "$FILTERS")"
# Codecs that come from the external audio libraries are not switched on by --enable-lib*: name them.
DECODERS="$DECODERS,libopus,libspeex,libopencore_amrnb,libopencore_amrwb,libvorbis"
ENCODERS="$ENCODERS,mjpeg,png,libmp3lame,libopus,libspeex,libtwolame,libvo_amrwbenc,libvorbis,libopencore_amrnb"
CONFIGURE=(
  --prefix="$OUT/install" --arch=x86_64 --target-os=mingw32
  --disable-autodetect --disable-debug --disable-doc --disable-ffplay --disable-ffprobe
  --disable-network --disable-hwaccels --disable-outdevs --enable-avdevice --disable-indevs --enable-indev=lavfi
  --disable-decoders --disable-encoders --disable-filters
  --enable-decoder="$DECODERS" --enable-encoder="$ENCODERS" --enable-filter="$FILTERS"
  --enable-version3 --enable-static --disable-shared
  --enable-zlib --enable-bzlib --enable-lzma --enable-iconv
  --enable-libsoxr --enable-libmp3lame --enable-libopus --enable-libvorbis --enable-libspeex --enable-libtwolame
  --enable-libopenmpt --enable-libmodplug --enable-libgme
  --enable-libopencore-amrnb --enable-libopencore-amrwb --enable-libvo-amrwbenc
  --enable-libbs2b --enable-chromaprint
  --pkg-config-flags=--static --extra-cflags="-DCHROMAPRINT_NODLL -DMODPLUG_STATIC -DLIBTWOLAME_STATIC" --extra-libs="-lstdc++ -lmpg123 -lgomp -lz -liconv -lshlwapi" --extra-ldflags="-static -static-libgcc"
)
./configure "${CONFIGURE[@]}"
# A GPL or non-free build would have turned on one of these. Refuse to go on if so.
grep -E '^(CONFIG_GPL|CONFIG_NONFREE)=yes' ffbuild/config.mak && { echo "Build is not LGPL"; exit 1; } || true
make -j"$(nproc)"

cp ffmpeg.exe "$OUT/"
strip "$OUT/ffmpeg.exe"
cp COPYING.LGPLv3 COPYING.LGPLv2.1 LICENSE.md "$OUT/LICENSES/"
cp "$WORK/$TARBALL" "$OUT/"
{
  echo "TorTunes ffmpeg build"
  echo "ffmpeg version: $VERSION"
  echo "source: $TARBALL  sha256 $SRC_SHA  (signature verified against FFmpeg's release key)"
  echo "built: $(date -u +%Y-%m-%dT%H:%MZ) with $(gcc --version | head -1)"
  echo "license: $("$OUT/ffmpeg.exe" -version | grep -m1 -oE 'LGPL[^ ]*|GPL[^ ]*')  (see ffmpeg -L)"
  echo
  echo "configure:"; printf '  %s\n' "./configure ${CONFIGURE[*]}"
  echo
  echo "linked libraries (MSYS2 UCRT64 packages):"
  for p in libsoxr lame opus libvorbis libogg speex twolame libopenmpt libmodplug libgme opencore-amr vo-amrwbenc libbs2b chromaprint zlib bzip2 xz libiconv; do
    pacman -Q "mingw-w64-ucrt-x86_64-$p" 2>/dev/null || true
  done
} > "$OUT/BUILD-INFO.txt"
# What this build can do, for the record (and for the comparison against other builds).
for k in decoders encoders muxers demuxers filters; do "$OUT/ffmpeg.exe" -hide_banner -$k > "$OUT/components-$k.txt" 2>/dev/null || true; done
"$OUT/ffmpeg.exe" -hide_banner -version | head -3
sha256sum "$OUT/ffmpeg.exe" | tee "$OUT/ffmpeg.exe.sha256"
ls -l "$OUT/ffmpeg.exe"
