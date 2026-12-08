#!/bin/zsh
# KomariMacLink.app を作る。使い方: ./build.sh
# 注意: 作り直すと macOS は「別のアプリ」とみなすので、画面収録とアクセシビリティの許可をやり直す必要がある。
set -e
cd "$(dirname "$0")"

APP="KomariMacLink.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"

swiftc -O -import-objc-header CGVirtualDisplay.h main.swift -o "$APP/Contents/MacOS/KomariMacLink"

cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleIdentifier</key><string>com.komariar.maclink</string>
    <key>CFBundleName</key><string>KomariMacLink</string>
    <key>CFBundleExecutable</key><string>KomariMacLink</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>1.0</string>
    <key>CFBundleVersion</key><string>1</string>
    <key>LSMinimumSystemVersion</key><string>14.0</string>
    <key>LSUIElement</key><true/>
    <key>NSLocalNetworkUsageDescription</key><string>Finds the PICO headset on the same Wi-Fi to send this Mac's screen to it.</string>
</dict>
</plist>
PLIST

codesign --force --sign - "$APP"
echo "built: $(pwd)/$APP"
