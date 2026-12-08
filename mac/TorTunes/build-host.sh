#!/bin/bash
# Xcode runs this after building the app: publishes the C# helper for Apple Silicon into the app bundle and signs it ad hoc.
set -euo pipefail
repo="$(cd "$SRCROOT/../.." && pwd)"
dotnet="${DOTNET:-/usr/local/share/dotnet/dotnet}" # Xcode's PATH doesn't include it
[ -x "$dotnet" ] || dotnet="$(command -v dotnet || true)"
[ -x "$dotnet" ] || { echo "error: the .NET SDK isn't installed (see MAC-PLAN.md)"; exit 1; }
[ -f "$repo/tools/bass/libbass.dylib" ] || { echo "error: BASS is missing. Run scripts/get-native-deps.sh once."; exit 1; }

out="$TARGET_BUILD_DIR/$CONTENTS_FOLDER_PATH/Resources/host"
rm -rf "$out"
# bin/ and obj/ go to the build folder, not into the repo: the repo sits in iCloud Drive, whose file provider can block writes there ("Access denied").
# A clean environment: Xcode exports hundreds of its own settings (CONFIGURATION, SDKROOT, ...) and MSBuild would read them as its own.
env -i HOME="$HOME" PATH="/usr/bin:/bin:/usr/sbin:/sbin" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 \
    "$dotnet" publish "$repo/src/TorTunes.MacHost" -c Release -r osx-arm64 --self-contained -o "$out" --artifacts-path "$TARGET_TEMP_DIR/dotnet-artifacts" -v q -nologo
# Everything that is code must be signed for Apple Silicon to run it. Ad hoc is enough for this Mac.
find "$out" \( -name '*.dylib' -o -name 'TorTunesHost' \) -exec codesign --force --sign - {} \; 2>&1 | grep -v "replacing existing signature" || true
