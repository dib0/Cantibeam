#!/usr/bin/env bash
# Publishes Cantibeam for macOS as Cantibeam.app, zipped. Run it on a Mac: the app is signed ad hoc there, which
# Apple silicon needs before it runs anything. Usage: build/publish-macos.sh [version] [rid]   (rid: osx-arm64 or osx-x64)
# The app is not notarised: the first time, open it with right-click > Open (or allow it in System Settings >
# Privacy & Security). Video and audio use VLC from videolan.org in the Applications folder.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
version="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props" | head -1)}"
rid="${2:-osx-arm64}"
out="$root/artifacts/publish/$rid"
stage="$root/artifacts/macos-$rid"
app="$stage/Cantibeam.app"

dotnet publish "$root/src/Cantibeam.App/Cantibeam.App.csproj" -c Release -r "$rid" -o "$out" -p:Version="$version"

rm -rf "$stage" && mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp -R "$out/." "$app/Contents/MacOS/"
chmod 755 "$app/Contents/MacOS/Cantibeam"

# The icon, in the sizes macOS asks for.
iconset="$stage/cantibeam.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$root/src/Cantibeam.App/Assets/cantibeam.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
  sips -z "$((size * 2))" "$((size * 2))" "$root/src/Cantibeam.App/Assets/cantibeam.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/cantibeam.icns"
rm -rf "$iconset"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Cantibeam</string>
  <key>CFBundleDisplayName</key><string>Cantibeam</string>
  <key>CFBundleIdentifier</key><string>io.github.dib0.Cantibeam</string>
  <key>CFBundleExecutable</key><string>Cantibeam</string>
  <key>CFBundleIconFile</key><string>cantibeam</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSMicrophoneUsageDescription</key><string>Cantibeam listens to the microphone for live captions and to find Bible references in the sermon, and records the service, only when you turn that on.</string>
  <key>NSCameraUsageDescription</key><string>Cantibeam can show a camera as a slide background.</string>
  <key>NSLocalNetworkUsageDescription</key><string>Phones, tablets, the Stream Deck plugin and Companion reach Cantibeam over the local network.</string>
  <key>NSAppTransportSecurity</key>
  <dict><key>NSAllowsArbitraryLoadsInWebContent</key><true/><key>NSAllowsLocalNetworking</key><true/></dict>
  <key>CFBundleDocumentTypes</key>
  <array>
    <dict>
      <key>CFBundleTypeName</key><string>Cantibeam schedule</string>
      <key>CFBundleTypeRole</key><string>Editor</string>
      <key>LSHandlerRank</key><string>Owner</string>
      <key>CFBundleTypeExtensions</key><array><string>cbschedule</string></array>
      <key>CFBundleTypeIconFile</key><string>cantibeam</string>
    </dict>
  </array>
</dict>
</plist>
PLIST

codesign --force --deep --sign - "$app"
zip="$root/artifacts/cantibeam-$version-$rid.zip"
rm -f "$zip"
ditto -c -k --keepParent "$app" "$zip"
(cd "$root/artifacts" && shasum -a 256 "$(basename "$zip")" > "$(basename "$zip").sha256")
echo "Built $zip"
