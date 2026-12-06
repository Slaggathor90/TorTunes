# TorTunes — distribution and licenses

*Status: plan only, nothing implemented. Written 2026-12-06. This is not legal advice; where a licence matters, read the text itself (links at the bottom).*

## Decisions (Tor, 2026-12-06)

- **Audience:** not for the public yet, but nothing we build now should need major rework to open it up later. Anyone should eventually be able to download it and **either build it themselves or use an installer** if that's not too much hassle.
- **No paid signing:** no Microsoft Store fee, no Microsoft signing service, no Apple Developer account.
- **Respect every licence, and bundle only what the app needs.** Add an in-app licences section where required.
- **One repo** (the engine is shared; see `MAC-PLAN.md` and `PARITY.md`). Downloads live on the repo's Releases page, one file per platform.
- The app stays **non-commercial** (see BASS below).
- **ffmpeg is not bundled:** Settings → Tools gets a **"Get ffmpeg"** button (Windows and Mac).
- **Windows download:** whatever is easiest for the user, which is the **portable zip** (unzip and run). The MSIX with its certificate stays as an optional extra.
- **Mac:** **Apple Silicon only**, and **no Homebrew**: the same "Get ffmpeg" button, from a pinned download (below).
- **No donation links** for now (BASS terms).

## What we bundle today, and what the licence says

| Component | Licence (as understood) | Today | Plan |
|---|---|---|---|
| **BASS** (+ bassflac, bassopus, bassmix, basswasapi) | Free for non-commercial use; commercial use needs a paid licence. Read from `bass.txt` in the download: "If you are a non-commercial entity (eg. an individual) and you are not making any money from your product (through sales/advertising/etc), then you can use BASS in it for free." Nothing in it forbids shipping the DLLs with a free app, but it doesn't say so either. | DLLs downloaded by `scripts/get-native-deps.ps1`, and on the Mac the four `.dylib` files (no WASAPI) by `scripts/get-native-deps.sh` (not committed); bundled in our MSIX | Bundle only the five DLLs we use, with the licence text and an attribution. Keep the app free of sales and ads. If that ever changes (a paid version, a site with ads), buy the matching BASS licence first. Un4seen invites licensing questions (the address is in `bass.txt`); ask them if unsure, for example about a donation button. |
| **ffmpeg** | The build we bundle (Gyan "full") is configured `--enable-gpl --enable-version3` with x264, x265 and many more. Redistributing it brings GPL v3 duties (source for that exact build, licence text), and it's **231 MB** of which we use a few audio features. | `tools/ffmpeg.exe`, bundled in our MSIX | See "ffmpeg" below. |
| TagLibSharp | LGPL 2.1 | NuGet, linked as a DLL | Ship the licence text; the DLL stays replaceable (it is). |
| Dapper | Apache 2.0 | NuGet | Notice in the licences file. |
| CommunityToolkit.Mvvm, ManagedBass, Microsoft.Data.Sqlite, SkiaSharp, System.IO.Hashing | MIT | NuGet | Notice in the licences file. |
| Windows App SDK | Microsoft terms | NuGet / runtime | Notice in the licences file. |
| **MusicBrainz, Cover Art Archive, AcoustID** (services) | Free for non-commercial use with an identifying User-Agent; AcoustID needs an application key | Each user pastes their own AcoustID key | Keep it that way. Credit all three in the licences section. Cover images belong to their rights holders. |
| Icons | Segoe Fluent icons are a Windows system font and can't be shipped elsewhere; SF Symbols are licensed for Apple-platform apps | Segoe glyphs in the Windows app | Mac uses SF Symbols. Nothing to bundle. |

*Versions and exact licence texts must be re-checked when the notices file is generated; the table above is from memory of each project plus the BASS text and ffmpeg's legal page.*

### ffmpeg

**Decided (2026-12-06): not bundled, and we build our own small LGPL ffmpeg for both platforms** (Windows x64 and Apple Silicon). Settings → Tools gets a **"Get ffmpeg"** button that downloads it into the app's own data folder; the app looks there first. The download is checked against a fixed SHA-256 checksum before use. It's published as a Release asset together with its source, the configure line and the licence texts, which is what the LGPL asks for. Downloaded by our own app, the file shouldn't trigger Gatekeeper's quarantine prompt on Mac; *to verify on the Mac.* On Mac the program must be ad-hoc signed to run; our build script does that.

**What the app actually needs from ffmpeg** (read from the code, 2026-12-06):
- **Converting:** read any format we scan, resample with soxr (`aresample=resampler=soxr:precision=28:dither_method=triangular`), write **FLAC only** (compression level 5, 16 or 24 bit). Lossy files are never converted, so **no MP3, AAC or Opus encoders** are needed.
- **Waveforms:** decode to raw 16-bit PCM over a pipe.
- **AcoustID fingerprints:** ffmpeg's `chromaprint` output, which needs libchromaprint built with ffmpeg's own FFT (the FFTW alternative is GPL).
- **Reading:** FLAC, MP3, AAC/M4A/ALAC, WAV, AIFF, Ogg Vorbis and Opus, all through ffmpeg's own decoders.

That list is the **minimum**, not what we build. **Rule (Tor, 2026-12-06): don't cut audio functionality that other sound files might need. Video can go; audio stays.** So the build includes **every audio decoder, demuxer, encoder, muxer and audio filter ffmpeg offers** (all of ffmpeg's built-in audio support, for example WMA, APE, WavPack, TTA, DSD, AC-3/E-AC-3/DTS, AMR, tracker modules), plus the audio libraries whose licences allow it: libsoxr, libmp3lame, libopus, libvorbis, libspeex, libtwolame, libshine, libopenmpt, libmodplug, libgme, libopencore-amr, libchromaprint (with ffmpeg's own FFT). What's left out is video codecs and filters, hardware video acceleration, subtitles, network protocols and capture devices, **plus the few audio features whose libraries are GPL-only**, which cannot go in an LGPL build: pitch and time stretching (`librubberband`) and CD reading (`libcdio`). The current sync, scanner and AcoustID code uses none of those. Another reason for our own build: a generic LGPL build such as BtbN's may lack chromaprint and some of these audio libraries.

Expected size: well under 231 MB, probably tens of MB, since most of that build is video. The exact set of libraries is checked against their licences when the build script is written, and the list goes into `THIRD-PARTY-NOTICES.md`.

**Licences to confirm when building:** ffmpeg itself without `--enable-gpl` or `--enable-nonfree` (LGPL; that also rules out `libfdk_aac`, which is non-free), and each audio library above (libsoxr, libmp3lame and libtwolame LGPL; libopus and libvorbis BSD; libopencore-amr Apache; libchromaprint to check). Any library that turns out GPL-only or non-free is dropped and named in the notes. The "GPL-only" claims for rubberband and libcdio are from memory: verify.

**"No effect on quality" is a test, not an assumption.** The things that decide output quality (the FLAC encoder, soxr at precision 28, triangular dither) are the same components as in the current build, but versions may differ. Before switching Windows:
1. Convert a test set that covers every conversion rule (each source rate and bit depth we reduce) with the current build and with ours.
2. Decode both outputs to PCM and compare. Expect them bit-identical; if the dither differs, require the difference to sit at the dither noise floor and nowhere else.
3. Compare the AcoustID fingerprints and the waveform data for the same files: they must match.
4. All 157 sync tests pass with our build.

If any of these fails, Windows keeps its current ffmpeg until it's fixed (the button then downloads the vendor's own build, so we still redistribute nothing). Mac has no earlier build to compare with, so it uses the same test set against Windows output.

**Result (2026-12-06, Windows):** `scripts\build-ffmpeg.ps1` builds ffmpeg 9.1 from the official source (signature checked against FFmpeg's release key) with MSYS2: **LGPL v3, 23.7 MB** (11 MB zipped; the Gyan build is 231 MB). Quality test `scripts\compare-ffmpeg.ps1`, against the current Gyan 9.1 build: **all 112 checks bit-identical** (conversions with the app's exact arguments for 16 source files at 4 targets, decoding of every source format, AcoustID fingerprints, waveforms). All 439 tests, including the 157 sync tests, pass with our build in place of the old one. Audio decoders 211 vs 233, encoders 80 vs 92; what is missing, and why:
- GPL-only in ffmpeg itself (not allowed in an LGPL build): game-audio decoders ahx, rka, 8svx, adpcm_circus, adpcm_ima_hvqm/escape/magix/pda, adpcm_n64, adpcm_psxc, s302m, dvaudio, comfortnoise.
- No static library in MSYS2, or no package at all: codec2, gsm, ilbc, lc3, shine (and the Windows-only MediaFoundation AAC/MP3 encoders). The built-in AAC and the LAME MP3 encoder cover those formats.
- Audio filters that only draw pictures (showwaves, showspectrum and similar) and filters needing GPL or missing libraries (rubberband, ladspa, flite, whisper, sofalizer, zmq).
- Kept on purpose for the test suites: the test-signal source (`-f lavfi`), the colour source, scaler, and JPEG/PNG encoders.
If one of the dropped items is ever needed, add it to `scripts/build-ffmpeg.sh` (or build the library from source) and re-run the comparison.

**Cost we take on:** ffmpeg decodes files from the internet, so we rebuild when ffmpeg publishes security fixes. The build scripts live in `scripts/` so a rebuild is one command per platform.
## Routes to a working app

**Windows**
1. **Build from source** (README, exists).
2. **Portable zip, unsigned (the main download; easiest for users).** Unzip and run. Windows SmartScreen shows a warning on first run ("More info" → "Run anyway"), and the README says so. Needs the app to run unpackaged: *to verify; the MSIX data folder behaves differently.*
3. **MSIX with our personal certificate (optional, "advanced").** For others it needs the certificate trusted once, with administrator permission. We can ship `TorTunes.cer` plus an `Install-TorTunes.ps1` that trusts it and installs. It works, but asks people to trust a personal certificate, so it's not the main route. It stays as the way Tor installs it himself.

**Mac** (after the Mac app exists)
1. **Build from source** with an update script (the plan's `Update TorTunes.command`): builds on their machine, no warnings.
2. **Zipped `.app`, ad-hoc signed, Apple Silicon only.** Gatekeeper blocks it; people approve it once in System Settings → Privacy & Security. Write down the exact steps in the README for the macOS versions we support, because Apple has changed them between releases.

No route needs paid signing. The cost is a warning on first run, which the README explains.

## In the app: "About and licences"

- **Windows:** a section at the bottom of Settings (the page already has Tools and data and a version line). **Mac:** the standard About window plus a Licences panel.
- Content, the same on both, kept in one shared file so the two apps can't drift: app name and version, "free, non-commercial, MIT licence", and a list of components with licence and link. Specific notices: BASS (© Un4seen Developments, free for non-commercial use), ffmpeg (LGPL, version, source link), and credits for MusicBrainz, Cover Art Archive and AcoustID. A button opens the full licence texts (`THIRD-PARTY-NOTICES.md`).
- `THIRD-PARTY-NOTICES.md` at the repo root, generated by a script from the packages we use, checked in, and included with every release.

## Ready to go public: checklist (no rework needed later)

- [x] Scan the git history for anything personal or secret (2026-12-06): all 124 commits use the GitHub no-reply address; no personal email, user paths or key-like strings in any commit or tracked file; no databases, certificates or key files tracked.
- [x] Decide what stays in the repo (2026-12-06): `CLAUDE.md` and the copyright line use Tor's first name and public GitHub handle only, so they stay; `Claude outputs/` (a LinkedIn image) is git-ignored; `branding/` is the app's own icon art and stays.
- [x] `LICENSE` (MIT), `THIRD-PARTY-NOTICES.md`, README Download and privacy sections (Windows done 2026-12-06; Mac added with the Mac app).
- [ ] Release assets per version on GitHub Releases: Windows zip and MSIX (+ `.cer` and install script), Mac zip, `THIRD-PARTY-NOTICES.md`, and a checksums file. One version number for both apps.
- [x] Packaging scripts: `package-portable.ps1`, `install-msix.ps1` next to `build-installer.ps1` (done); `package-mac.sh` later.
- [ ] Optional later: GitHub Actions to build and attach releases (free on public repos; Mac builds need a Mac runner).
- [x] Privacy note in the README (done).

## A future website

Nothing here blocks it. Point download links at the repo's latest Release so the site never needs updating per version. Keep the site free of ads and sales while BASS is in use.

## Rule for new work

Before adding any bundled library, font, icon set, sound or image: check its licence, add it to `THIRD-PARTY-NOTICES.md` and the licences section, and prefer not bundling what the user can fetch themselves.

## Decided (2026-12-06)

1. ffmpeg: not bundled; "Get ffmpeg" button; **our own small LGPL build on both Windows and Mac**, switching Windows once the quality test passes.
2. Windows: portable zip as the main download; MSIX optional.
3. Mac: Apple Silicon only, no Homebrew.
4. Donation links: not for now. If wanted later, ask Un4seen first.

## Steps (not started, in order)

1. ~~Write the ffmpeg build script~~ **Built and checked 2026-12-06** (see "Result" below). **Published 2026-12-06** as Release `ffmpeg-9.1`; `FfmpegRelease.Current` points at it, the installer and portable zip no longer bundle ffmpeg, and a network test (`TORTUNES_NETWORK_TESTS=1`) downloads, verifies and runs the real release. For a new ffmpeg version: build, package, publish a new Release, update `Current`. Original text: Write the ffmpeg build script (in `scripts/`), keeping all audio support as described above, build the small LGPL ffmpeg for Windows, and run the quality comparison above. If it passes: add the "Get ffmpeg" button with checksum verification and stop bundling ffmpeg.
2. ~~Generate `THIRD-PARTY-NOTICES.md` with a script; add the licences section to Settings.~~ Done 2026-12-06 (`scripts/make-notices.ps1`, `AboutInfo`, Settings "About and licences"). Re-run the script when packages change; the ffmpeg line in `scripts/notices-extra.md` needs updating once our own build exists.
3. ~~Check the app runs unpackaged; write `package-portable.ps1`.~~ Done 2026-12-06: `scripts/package-portable.ps1` makes `dist/TorTunes-<version>-win-x64.zip` (about 98 MB, no ffmpeg); an unzipped copy starts and runs on its own.
4. ~~Write the install script for the MSIX route.~~ Done 2026-12-06: `scripts/install-msix.ps1` (trusts the release's `.cer`, installs the `.msix`); `build-installer.ps1 -Install` stays for development.
5. ~~Public-readiness checklist: history scan, README download and build sections.~~ Done 2026-12-06 except the items that need Tor (below).
6. Mac equivalents once the Mac app exists, including the script that builds our small ffmpeg for Apple Silicon and the Release that holds it.

## Sources

- BASS licence: `bass.txt` in https://www.un4seen.com/files/bass24.zip (read 2026-12-06)
- FFmpeg legal page and LGPL checklist: https://www.ffmpeg.org/legal.html
- Generic LGPL ffmpeg builds (reference, not used): https://github.com/BtbN/FFmpeg-Builds
- Mac static ffmpeg leads (unverified, not relied on): https://ffmpeg.martin-riedl.de, https://www.osxexperts.net, https://evermeet.cx/ffmpeg/
