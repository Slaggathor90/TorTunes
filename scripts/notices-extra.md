## Components that are not NuGet packages

- **BASS** (bass, bassflac, bassopus, bassmix, basswasapi), © Un4seen Developments, https://www.un4seen.com. Free for non-commercial use. TorTunes is free and has no sales or ads; BASS must be licensed separately for any commercial use.
- **ffmpeg**, https://ffmpeg.org, used as a separate program for conversion, waveforms and identifying songs by sound. TorTunes' own build is licensed under the GNU LGPL version 3 (no GPL or non-free parts). The exact source, the configure line and the licence texts are attached to the release that contains the build (`BUILD-INFO.txt`, `LICENSES/`, `ffmpeg-<version>.tar.xz`). TorTunes does not link to ffmpeg, it runs `ffmpeg` as its own program. Libraries built into it:
  - LGPL: libsoxr, LAME (libmp3lame), TwoLAME, libgme, Chromaprint, mpg123, libiconv.
  - BSD or similar: Opus, libvorbis and libogg, Speex, libopenmpt, libmodplug (public domain), libbs2b (MIT), zlib, bzip2, xz.
  - Apache 2.0: opencore-amr, vo-amrwbenc (these make the build LGPL v3).
  - GCC runtime (libgomp, libstdc++): GPL with the GCC Runtime Library Exception.
- **Windows App SDK / WinUI 3**, © Microsoft, used under Microsoft's licence terms for the Windows App SDK.

## Online services (used only when you ask)

- **MusicBrainz** (https://musicbrainz.org): metadata, free for non-commercial use, data under CC0 and CC BY-NC-SA where stated.
- **Cover Art Archive** (https://coverartarchive.org): cover images. The pictures belong to their rights holders.
- **AcoustID** (https://acoustid.org): audio fingerprint lookup with your own application key.
