#!/usr/bin/env bash
# Builds TorTunes' own small LGPL ffmpeg (ffmpeg only; no ffprobe/ffplay) from the official source.
# Windows: run inside MSYS2 UCRT64 (see scripts/build-ffmpeg.ps1, which does that for you).
# Mac (Apple Silicon): run in Terminal with Homebrew; needs
#   brew install pkgconf cmake gnupg libsoxr lame opus libvorbis libogg speex two-lame libopenmpt libmodplug game-music-emu opencore-amr vo-amrwbenc libbs2b chromaprint xz mpg123
#   (soxr, bs2b and chromaprint have no static library in Homebrew, so the script builds those three itself from the sources Homebrew fetches and checksums.)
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
# Some of the libraries' build systems (soxr's CMake) break on spaces in a path, and a Mac folder can have them (iCloud Drive).
[ "$(uname)" = Darwin ] && WORK="$HOME/.cache/tortunes-ffmpeg-build"
OUT="$ROOT/dist/ffmpeg"
TARBALL="ffmpeg-$VERSION.tar.xz"
mkdir -p "$WORK" "$OUT/LICENSES"
cd "$WORK"

if [ "$(uname)" = Darwin ]; then
  MAC=1; EXE=""
  sha256() { shasum -a 256 "$@"; }
  jobs() { sysctl -n hw.ncpu; }
else
  MAC=0; EXE=".exe"
  sha256() { sha256sum "$@"; }
  jobs() { nproc; }
fi

if [ ! -f "$TARBALL" ]; then
  curl -fsSLO "https://ffmpeg.org/releases/$TARBALL"
  curl -fsSLO "https://ffmpeg.org/releases/$TARBALL.asc"
fi
# Verify the signature with FFmpeg's release key (fingerprint FCF986EA15E6E293A5644F10B4322F04D67658D8).
if command -v gpg >/dev/null; then
  curl -fsSL https://ffmpeg.org/ffmpeg-devel.asc | gpg --import 2>/dev/null || true
  gpg --verify "$TARBALL.asc" "$TARBALL" 2>&1 | grep -q "Good signature" || { echo "Source signature check FAILED"; exit 1; }
  gpg --verify "$TARBALL.asc" "$TARBALL" 2>&1 | tr -d ' ' | grep -q "FCF986EA15E6E293A5644F10B4322F04D67658D8" || { echo "Unexpected signing key"; exit 1; }
fi
SRC_SHA="$(sha256 "$TARBALL" | cut -d' ' -f1)"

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
if [ "$MAC" = 1 ]; then
  # Libraries the finished ffmpeg contains must be static, so it runs on a Mac that has no Homebrew. ld takes a .dylib over a .a
  # when both sit in one folder, so a folder holding only the .a files is searched first.
  BREW="$(brew --prefix)"
  DEPS="$WORK/deps"; mkdir -p "$DEPS/lib/pkgconfig"
  for a in mp3lame opus vorbis vorbisenc vorbisfile ogg speex twolame openmpt modplug gme opencore-amrnb opencore-amrwb vo-amrwbenc lzma mpg123; do
    [ -f "$BREW/lib/lib$a.a" ] || { echo "Missing static lib$a.a (brew install the library)"; exit 1; }
    ln -sf "$BREW/lib/lib$a.a" "$DEPS/lib/"
  done
  fetch_source() { # fetch_source <formula> <dir>: the source Homebrew checks against its recorded SHA-256, unpacked
    brew fetch --formula --build-from-source "$1" >/dev/null
    rm -rf "$2" && mkdir -p "$2" && tar -xf "$(brew --cache --formula --build-from-source "$1")" -C "$2" --strip-components=1
  }
  # ponytail: built libraries are reused; delete ~/.cache/tortunes-ffmpeg-build to rebuild them (after a Homebrew update, say)
  if [ ! -f "$DEPS/lib/libsoxr.a" ]; then
  fetch_source libsoxr "$WORK/soxr-src"
  cmake -S "$WORK/soxr-src" -B "$WORK/soxr-build" -DCMAKE_INSTALL_PREFIX="$DEPS" -DBUILD_SHARED_LIBS=OFF -DBUILD_TESTS=OFF \
    -DWITH_OPENMP=OFF -DWITH_LSR_BINDINGS=OFF -DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_POLICY_VERSION_MINIMUM=3.5 >/dev/null
  cmake --build "$WORK/soxr-build" -j"$(jobs)" >/dev/null && cmake --install "$WORK/soxr-build" >/dev/null
  fi
  if [ ! -f "$DEPS/lib/libchromaprint.a" ]; then
  fetch_source chromaprint "$WORK/chromaprint-src"
  cmake -S "$WORK/chromaprint-src" -B "$WORK/chromaprint-build" -DCMAKE_INSTALL_PREFIX="$DEPS" -DBUILD_SHARED_LIBS=OFF -DBUILD_TOOLS=OFF \
    -DBUILD_TESTS=OFF -DFFT_LIB=vdsp -DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_POLICY_VERSION_MINIMUM=3.5 >/dev/null
  cmake --build "$WORK/chromaprint-build" -j"$(jobs)" >/dev/null && cmake --install "$WORK/chromaprint-build" >/dev/null
  fi
  if [ ! -f "$DEPS/lib/libbs2b.a" ]; then
  fetch_source libbs2b "$WORK/bs2b-src"
  (cd "$WORK/bs2b-src" && ./configure --prefix="$DEPS" --disable-shared --enable-static --without-sndfile >/dev/null && make -C src bin_PROGRAMS= -j"$(jobs)" install >/dev/null && make install-pkgconfigDATA >/dev/null) # the library only, not its command-line tool
  fi
  # Our static folder first, then everything else the pkg-config files point at.
  export PKG_CONFIG_PATH="$DEPS/lib/pkgconfig:$BREW/lib/pkgconfig"
  for a in soxr bs2b chromaprint; do ls "$DEPS/lib/lib$a.a" >/dev/null; done
  PLATFORM_CONFIGURE=(
    --arch=arm64 --target-os=darwin
    # No minimum macOS is claimed: Homebrew builds the libraries for the macOS it runs on, so the result needs at least that one.
    --extra-cflags="-I$DEPS/include -I$BREW/include" --extra-ldflags="-L$DEPS/lib"
    --extra-libs="-lc++ -lmpg123 -liconv -lz -framework Accelerate"
  )
else
  PLATFORM_CONFIGURE=(
    --arch=x86_64 --target-os=mingw32
    --extra-cflags="-DCHROMAPRINT_NODLL -DMODPLUG_STATIC -DLIBTWOLAME_STATIC" --extra-libs="-lstdc++ -lmpg123 -lgomp -lz -liconv -lshlwapi" --extra-ldflags="-static -static-libgcc"
  )
fi
CONFIGURE=(
  --prefix="$WORK/install" "${PLATFORM_CONFIGURE[@]}"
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
  --pkg-config-flags=--static
)
./configure "${CONFIGURE[@]}"
# A GPL or non-free build would have turned on one of these. Refuse to go on if so.
grep -E '^(CONFIG_GPL|CONFIG_NONFREE)=yes' ffbuild/config.mak && { echo "Build is not LGPL"; exit 1; } || true
make -j"$(jobs)"

cp "ffmpeg$EXE" "$OUT/"
strip "$OUT/ffmpeg$EXE"
# Apple Silicon will not run unsigned code; ad hoc is enough (a file the app downloads itself carries no quarantine flag).
[ "$MAC" = 1 ] && codesign --force --sign - "$OUT/ffmpeg"
cp COPYING.LGPLv3 COPYING.LGPLv2.1 LICENSE.md "$OUT/LICENSES/"
cp "$WORK/$TARBALL" "$OUT/"
{
  echo "TorTunes ffmpeg build"
  echo "ffmpeg version: $VERSION"
  echo "source: $TARBALL  sha256 $SRC_SHA  (signature verified against FFmpeg's release key)"
  echo "built: $(date -u +%Y-%m-%dT%H:%MZ) with $(cc --version | head -1)"
  echo "license: $("$OUT/ffmpeg$EXE" -L 2>&1 | grep -m1 -oE 'GNU (Lesser )?General Public License')  (see ffmpeg -L)"
  echo
  echo "configure:"; printf '  %s\n' "./configure ${CONFIGURE[*]}"
  echo
  if [ "$MAC" = 1 ]; then
    echo "linked libraries (Homebrew versions; soxr, chromaprint and bs2b built from the sources Homebrew fetched):"
    for p in libsoxr lame opus libvorbis libogg speex two-lame libopenmpt libmodplug game-music-emu opencore-amr vo-amrwbenc libbs2b chromaprint xz mpg123; do
      brew list --versions "$p" 2>/dev/null || true
    done
    echo; echo "dynamic libraries the binary needs (only the system's):"; otool -L "$OUT/ffmpeg" | tail -n +2
  else
    echo "linked libraries (MSYS2 UCRT64 packages):"
    for p in libsoxr lame opus libvorbis libogg speex twolame libopenmpt libmodplug libgme opencore-amr vo-amrwbenc libbs2b chromaprint zlib bzip2 xz libiconv; do
      pacman -Q "mingw-w64-ucrt-x86_64-$p" 2>/dev/null || true
    done
  fi
} > "$OUT/BUILD-INFO.txt"
# What this build can do, for the record (and for the comparison against other builds).
for k in decoders encoders muxers demuxers filters; do "$OUT/ffmpeg$EXE" -hide_banner -$k > "$OUT/components-$k.txt" 2>/dev/null || true; done
"$OUT/ffmpeg$EXE" -hide_banner -version | head -3
sha256 "$OUT/ffmpeg$EXE" | tee "$OUT/ffmpeg$EXE.sha256"
ls -l "$OUT/ffmpeg$EXE"
