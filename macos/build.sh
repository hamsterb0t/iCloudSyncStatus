#!/bin/bash
# Builds dist/iCloud Sync Status.app for Apple silicon and Intel, and a zip of it.
# Needs macOS 13 and the Xcode command line tools (xcode-select --install).
set -euo pipefail
cd "$(dirname "$0")"
repo=$(cd .. && pwd); dist="$repo/dist"; app="$dist/iCloud Sync Status.app"
archs=()
for a in arm64 x86_64; do
  swift build -c release --triple "$a-apple-macosx13.0" --product iCloudSyncStatus
  archs+=("$(swift build -c release --triple "$a-apple-macosx13.0" --show-bin-path)/iCloudSyncStatus")
done
rm -rf "$app"; mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources/locales"
lipo -create "${archs[@]}" -output "$app/Contents/MacOS/iCloudSyncStatus"
cp Info.plist "$app/Contents/"; cp "$repo"/locales/*.json "$app/Contents/Resources/locales/"
icons=$(mktemp -d)/AppIcon.iconset; mkdir "$icons"
for s in 16 32 128 256 512; do
  sips -z $s $s "$repo/docs/images/icon.png" --out "$icons/icon_${s}x$s.png" >/dev/null
  sips -z $((s * 2)) $((s * 2)) "$repo/docs/images/icon.png" --out "$icons/icon_${s}x$s@2x.png" >/dev/null
done
iconutil -c icns "$icons" -o "$app/Contents/Resources/AppIcon.icns"
codesign --force --sign "${SIGN_ID:--}" "$app" # "-": signed for this Mac only, without an Apple developer account
codesign --verify --strict "$app"
ditto -c -k --keepParent "$app" "$dist/iCloudSyncStatus-mac.zip"
echo "built $app"
