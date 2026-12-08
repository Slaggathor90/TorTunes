# TorTunes for Mac (SwiftUI)

The Mac app is native SwiftUI. The C# engine runs inside it as a helper program (`BRIDGE.md`). The Windows app is untouched.

## One-time setup on this Mac

1. Xcode, the .NET 10 SDK and Homebrew are already installed.
2. In Terminal, in the repo folder: `brew install ffmpeg-full xcodegen` and `scripts/get-native-deps.sh` (downloads the BASS audio libraries, free for non-commercial use).

## Build and open

1. Open `mac/TorTunes/TorTunes.xcodeproj` in Xcode.
2. Press the Run button (▶), or Cmd+R. The first build takes a few minutes: it builds the engine too.
3. If macOS says the app is from an unidentified developer: System Settings → Privacy & Security → "Open Anyway", once.

## Install and update (Applications)

Double-click `Update TorTunes.command` in the repo folder. It pulls the latest code, builds the Release app (outside the repo folder, in `~/Library/Caches/TorTunes-build`), puts it in `/Applications` and opens it. The first time, macOS may ask you to allow it once (Privacy & Security → Open Anyway).

## What to look at (the go/no-go check)

The window is a cover grid of the albums. Click **Add Folder…**, pick a folder with music (try a small one first), and watch the albums appear while it scans. Judge: does it feel like a Mac app, is scrolling smooth, do covers appear quickly? Tell Claude what you think before it builds the other views.

The app keeps its library cache in `~/Library/Application Support/TorTunes` and its engine log in `~/Library/Logs/TorTunes/host.log`. It never changes your music files.

## Checks Claude runs

- `dotnet test tests/TorTunes.MacHost.Tests`: the line protocol.
- `mac/check-host.sh`: the real helper on a throwaway library.
- `mac/check-app.sh`: builds the app and checks albums and covers arrive through the helper (throwaway library, never yours).

## If you add or rename Swift files

Run `xcodegen generate` in `mac/TorTunes` (Claude does this). `project.yml` is the source; the `.xcodeproj` is generated from it.
