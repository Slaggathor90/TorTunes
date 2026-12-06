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
| **BASS** (+ bassflac, bassopus, bassmix, basswasapi) | Free for non-commercial use; commercial use needs a paid licence. Read from `bass.txt` in the download: "If you are a non-commercial entity (eg. an individual) and you are not making any money from your product (through sales/advertising/etc), then you can use BASS in it for free." Nothing in it forbids shipping the DLLs with a free app, but it doesn't say so either. | DLLs downloaded by `scripts/get-native-deps.ps1` (not committed); bundled in our MSIX | Bundle only the five DLLs we use, with the licence text and an attribution. Keep the app free of sales and ads. If that ever changes (a paid version, a site with ads), buy the matching BASS licence first. Un4seen invites licensing questions (the address is in `bass.txt`); ask them if unsure, for example about a donation button. |
| **ffmpeg** | The build we bundle (Gyan "full") is configured `--enable-gpl --enable-version3` with x264, x265 and many more. Redistributing it brings GPL v3 duties (source for that exact build, licence text), and it's **231 MB** of which we use a few audio features. | `tools/ffmpeg.exe`, bundled in our MSIX | See "ffmpeg" below. |
| TagLibSharp | LGPL 2.1 | NuGet, linked as a DLL | Ship the licence text; the DLL stays replaceable (it is). |
| Dapper | Apache 2.0 | NuGet | Notice in the licences file. |
| CommunityToolkit.Mvvm, ManagedBass, Microsoft.Data.Sqlite, SkiaSharp, System.IO.Hashing | MIT | NuGet | Notice in the licences file. |
| Windows App SDK | Microsoft terms | NuGet / runtime | Notice in the licences file. |
| **MusicBrainz, Cover Art Archive, AcoustID** (services) | Free for non-commercial use with an identifying User-Agent; AcoustID needs an application key | Each user pastes their own AcoustID key | Keep it that way. Credit all three in the licences section. Cover images belong to their rights holders. |
| Icons | Segoe Fluent icons are a Windows system font and can't be shipped elsewhere; SF Symbols are licensed for Apple-platform apps | Segoe glyphs in the Windows app | Mac uses SF Symbols. Nothing to bundle. |

*Versions and exact licence texts must be re-checked when the notices file is generated; the table above is from memory of each project plus the BASS text and ffmpeg's legal page.*

### ffmpeg

Options, in my order of preference:

1. **Don't bundle it. Settings → Tools gets a "Get ffmpeg" button (chosen).** It downloads an **LGPL** build into the app's own data folder and the app looks there first. Smallest download. Settings already detects ffmpeg and shows an install hint.
   - **Windows:** BtbN publishes `lgpl` variants (they leave out GPL-only libraries such as x264 and x265). The button downloads one from a pinned address.
   - **Mac, without Homebrew:** I found **no official, verified LGPL ffmpeg for Apple Silicon**. Third-party static builds exist (osxexperts.net, ffmpeg.martin-riedl.de; evermeet.cx is Intel only), but their licence settings aren't something we've checked, and they can change or disappear. So the plan is **our own small audio-only LGPL build**, compiled once on the Mac with a script kept in the repo, ad-hoc signed (an Apple Silicon program must be signed to run), and published as a Release asset together with its source and configure line, which is what the LGPL asks for. The button downloads that.
   - **For both:** the app checks the download against a fixed SHA-256 checksum before using it, so a changed or tampered file is rejected. Downloaded by our own app, the file shouldn't trigger Gatekeeper's quarantine prompt; *to verify on the Mac.*
   - Later option: use our own minimal build on Windows too, for a smaller download than BtbN's (about 65–140 MB).
2. **Bundle an LGPL build.** Friendlier for users, but we'd then follow FFmpeg's LGPL checklist: no `--enable-gpl` or `--enable-nonfree`, the source for that exact build hosted next to our download, the configure line, and a credit line with the licence version and source link.
3. Keep bundling the current GPL build: not recommended.

Either way, **check that the LGPL build does everything the sync needs** before switching: `aresample` with `resampler=soxr`, triangular dither, and the encoders we write (FLAC, ALAC, AAC, MP3, Opus). The 157 sync tests, including the conversion rules, are the safety net: they must pass against the new build. Native build flags decide whether soxr and lame are included, so this is a real check, not an assumption.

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

- [ ] Scan the git history for anything personal or secret: paths, email addresses, keys. (Commits already use the GitHub no-reply address; the AcoustID key lives in app settings, not in code. Verify, don't assume.)
- [ ] Decide what stays in the repo: `CLAUDE.md` names Tor; `Claude outputs/` and `branding/` ownership; personal paths in docs.
- [ ] `LICENSE` (MIT) stays; add `THIRD-PARTY-NOTICES.md`; README gets a Download section and a Build-from-source section per platform.
- [ ] Release assets per version on GitHub Releases: Windows zip and MSIX (+ `.cer` and install script), Mac zip, `THIRD-PARTY-NOTICES.md`, and a checksums file. One version number for both apps.
- [ ] Packaging scripts: `package-portable.ps1` (new) next to `build-installer.ps1`; `package-mac.sh` later.
- [ ] Optional later: GitHub Actions to build and attach releases (free on public repos; Mac builds need a Mac runner).
- [ ] A short privacy note in the README: lookups send artist and album names to MusicBrainz, and sound fingerprints to AcoustID (already explained in Settings).

## A future website

Nothing here blocks it. Point download links at the repo's latest Release so the site never needs updating per version. Keep the site free of ads and sales while BASS is in use.

## Rule for new work

Before adding any bundled library, font, icon set, sound or image: check its licence, add it to `THIRD-PARTY-NOTICES.md` and the licences section, and prefer not bundling what the user can fetch themselves.

## Decided (2026-12-06)

1. ffmpeg: not bundled; "Get ffmpeg" button.
2. Windows: portable zip as the main download; MSIX optional.
3. Mac: Apple Silicon only, no Homebrew.
4. Donation links: not for now. If wanted later, ask Un4seen first.

## Still open

- **Mac ffmpeg source:** our own minimal LGPL build (recommended above) versus pointing the button at a third-party static build. Tor's call when we reach the Mac steps.
- Whether to also swap Windows to our own minimal build, for size.

## Steps (not started, in order)

1. Check an LGPL ffmpeg build (BtbN) against the sync tests; add the "Get ffmpeg" button with checksum verification; stop bundling ffmpeg.
2. Generate `THIRD-PARTY-NOTICES.md` with a script; add the licences section to Settings.
3. Check the app runs unpackaged; write `package-portable.ps1`.
4. Write the install script for the MSIX route.
5. Public-readiness checklist: history scan, README download and build sections.
6. Mac equivalents once the Mac app exists, including the script that builds our small ffmpeg for Apple Silicon and the Release that holds it.

## Sources

- BASS licence: `bass.txt` in https://www.un4seen.com/files/bass24.zip (read 2026-12-06)
- FFmpeg legal page and LGPL checklist: https://www.ffmpeg.org/legal.html
- LGPL ffmpeg builds for Windows: https://github.com/BtbN/FFmpeg-Builds
- Mac static ffmpeg leads (unverified, not relied on): https://ffmpeg.martin-riedl.de, https://www.osxexperts.net, https://evermeet.cx/ffmpeg/
