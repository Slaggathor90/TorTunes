#!/bin/bash
# Double-click on the Mac: gets the latest code, builds TorTunes and puts it in Applications.
# Built here on this Mac, so macOS does not show a security warning after each update.
# Needs (once): Xcode, the .NET 10 SDK, `brew install xcodegen`, and scripts/get-native-deps.sh.
set -euo pipefail
cd "$(dirname "$0")"
echo "Getting the latest code..."
git pull --ff-only
(cd mac/TorTunes && xcodegen generate -q)
build="$HOME/Library/Caches/TorTunes-build" # outside the repo (iCloud Drive can block writes inside it)
echo "Building (a few minutes the first time)..."
xcodebuild -project mac/TorTunes/TorTunes.xcodeproj -scheme TorTunes -configuration Release -derivedDataPath "$build" build -quiet
app="$build/Build/Products/Release/TorTunes.app"
[ -d "$app" ] || { echo "The build did not produce TorTunes.app. Scroll up for the error."; exit 1; }
# Quit a running copy so the files can be replaced.
osascript -e 'tell application "TorTunes" to quit' >/dev/null 2>&1 || true
sleep 1
rm -rf /Applications/TorTunes.app
cp -R "$app" /Applications/TorTunes.app
echo "Done: /Applications/TorTunes.app is up to date."
open /Applications/TorTunes.app
