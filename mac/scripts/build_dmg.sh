#!/bin/bash
# Builds Buddy.app with the Command Line Tools (no Xcode project needed),
# ad-hoc signs it, and packages it into a drag-to-Applications DMG.
#
#   ./scripts/build_dmg.sh            → build/Buddy.dmg
#
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SOURCE_DIR="$REPO_ROOT/BB"
BUILD_DIR="$REPO_ROOT/build"
APP_NAME="BB"
# What people see: the app is called Brains (the executable and data folders keep "BB").
DISPLAY_NAME="Brains"
BUNDLE_ID="com.brainsbalance.bb"
APP_VERSION="2.4.0"
APP_DIR="$BUILD_DIR/app.noindex/$DISPLAY_NAME.app"  # ".noindex": Spotlight / Launchpad skip it
DMG_PATH="$BUILD_DIR/$APP_NAME.dmg"
# FULL_EDITION=1 bundles the speech engine model and voices inside the app
# (~1 GB, works fully offline from the first launch, no downloads).
if [ "${FULL_EDITION:-0}" = "1" ]; then
    DMG_PATH="$BUILD_DIR/$APP_NAME-Full.dmg"
fi

# The macOS 27 SDK's SwiftUI needs a macro plugin that ships only with full
# Xcode, so prefer the newest SDK that the Command Line Tools can build against.
SDK_PATH=""
for candidate in MacOSX26.5.sdk MacOSX26.sdk MacOSX15.2.sdk; do
    if [ -d "/Library/Developer/CommandLineTools/SDKs/$candidate" ]; then
        SDK_PATH="/Library/Developer/CommandLineTools/SDKs/$candidate"
        break
    fi
done
[ -n "$SDK_PATH" ] || SDK_PATH="$(xcrun --show-sdk-path)"
echo "▸ SDK: $SDK_PATH"

rm -rf "$APP_DIR" "$DMG_PATH"
mkdir -p "$APP_DIR/Contents/MacOS" "$APP_DIR/Contents/Resources"

echo "▸ Compiling (arm64 + x86_64)…"
for arch in arm64 x86_64; do
    swiftc -O -target "$arch-apple-macos14.2" -sdk "$SDK_PATH" \
        -parse-as-library -swift-version 5 -module-name "$APP_NAME" \
        -import-objc-header "$REPO_ROOT/vendor/sherpa-onnx/include/c-api.h" \
        -L "$REPO_ROOT/vendor/sherpa-onnx/lib" -lsherpa-onnx-c-api \
        -Xlinker -rpath -Xlinker @executable_path/../Frameworks \
        "$SOURCE_DIR"/*/*.swift -o "$BUILD_DIR/$APP_NAME-$arch"
done
lipo -create "$BUILD_DIR/$APP_NAME-arm64" "$BUILD_DIR/$APP_NAME-x86_64" -output "$APP_DIR/Contents/MacOS/$APP_NAME"
rm -f "$BUILD_DIR/$APP_NAME-arm64" "$BUILD_DIR/$APP_NAME-x86_64"

echo "▸ Bundling on-device Whisper speech engine…"
WHISPER_DIR="$REPO_ROOT/vendor/whisper.cpp"
WHISPER_SERVER="$WHISPER_DIR/build/bin/whisper-server"
if [ ! -x "$WHISPER_SERVER" ]; then
    [ -d "$WHISPER_DIR" ] || git clone --depth 1 https://github.com/ggml-org/whisper.cpp.git "$WHISPER_DIR"
    cmake -S "$WHISPER_DIR" -B "$WHISPER_DIR/build" -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF \
        -DGGML_METAL=ON -DGGML_METAL_EMBED_LIBRARY=ON -DGGML_NATIVE=OFF -DWHISPER_BUILD_TESTS=OFF \
        -DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_OSX_DEPLOYMENT_TARGET=14.2 >/dev/null
    cmake --build "$WHISPER_DIR/build" --config Release -j 8 --target whisper-server >/dev/null
fi
cp "$WHISPER_SERVER" "$APP_DIR/Contents/Resources/whisper-server"
# Sign with BB's stable local identity (see signing/) so macOS keeps the
# Accessibility / Screen Recording permissions across updates. Ad-hoc
# signatures change every build, which silently breaks those permissions.
SIGNING_KEYCHAIN="$REPO_ROOT/signing/bb-signing.keychain-db"
SIGNING_IDENTITY="BB Local Code Signing"
if [ -f "$SIGNING_KEYCHAIN" ]; then
    security unlock-keychain -p bbsigning "$SIGNING_KEYCHAIN"
    CODESIGN_ARGS=(--keychain "$SIGNING_KEYCHAIN" --sign "$SIGNING_IDENTITY")
else
    echo "  (signing/ keychain missing — falling back to ad-hoc signing)"
    CODESIGN_ARGS=(--sign -)
fi
codesign --force --options runtime "${CODESIGN_ARGS[@]}" "$APP_DIR/Contents/Resources/whisper-server"

echo "▸ Building icon and resources…"
# App icon comes from the BB logo (BB/Resources/AppIconSource.png, 1024px).
ICONSET_DIR="$BUILD_DIR/AppIcon.iconset"
rm -rf "$ICONSET_DIR"; mkdir -p "$ICONSET_DIR"
ICON_SOURCE="$SOURCE_DIR/Resources/AppIconSource.png"
for iconSize in 16 32 128 256 512; do
    sips -z $iconSize $iconSize "$ICON_SOURCE" --out "$ICONSET_DIR/icon_${iconSize}x${iconSize}.png" >/dev/null
    doubleSize=$((iconSize * 2))
    sips -z $doubleSize $doubleSize "$ICON_SOURCE" --out "$ICONSET_DIR/icon_${iconSize}x${iconSize}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET_DIR" -o "$APP_DIR/Contents/Resources/AppIcon.icns"
rm -rf "$ICONSET_DIR"
# On-device voice engine (sherpa-onnx + ONNX Runtime, Apache-2.0 / MIT).
mkdir -p "$APP_DIR/Contents/Frameworks"
cp "$REPO_ROOT/vendor/sherpa-onnx/lib/libsherpa-onnx-c-api.dylib" "$REPO_ROOT/vendor/sherpa-onnx/lib/libonnxruntime.dylib" "$APP_DIR/Contents/Frameworks/"
if [ "${FULL_EDITION:-0}" = "1" ]; then
    echo "▸ Full edition: bundling Whisper model + natural voices…"
    BB_SUPPORT_DIR="$HOME/Library/Application Support/BB"
    mkdir -p "$APP_DIR/Contents/Resources/Models" "$APP_DIR/Contents/Resources/Voices"
    ditto "$BB_SUPPORT_DIR/models/ggml-large-v3-turbo-q5_0.bin" "$APP_DIR/Contents/Resources/Models/ggml-large-v3-turbo-q5_0.bin"
    ditto "$BB_SUPPORT_DIR/voices/kokoro-en-v0_19" "$APP_DIR/Contents/Resources/Voices/kokoro-en-v0_19"
    ditto "$BB_SUPPORT_DIR/voices/vits-piper-fa_IR-gyro-medium-int8" "$APP_DIR/Contents/Resources/Voices/vits-piper-fa_IR-gyro-medium-int8"
fi
# The brain glyph (BB's character + menu bar icon).
cp "$SOURCE_DIR/Resources/brain.png" "$APP_DIR/Contents/Resources/brain.png"
# BB's character (head-and-shoulders for the big mascot, face for small avatars).
cp "$SOURCE_DIR/Resources/character-bust.png" "$SOURCE_DIR/Resources/character-face.png" "$SOURCE_DIR/Resources/character-avatar.png" "$APP_DIR/Contents/Resources/"
# The hand-drawn teaching diagrams for the whiteboard card.
# The on-device depth model that gives 3D models their real shape (Apache-2.0).
ditto "$REPO_ROOT/vendor/depth/DepthAnythingV2SmallF16INT8.mlpackage" "$APP_DIR/Contents/Resources/DepthAnythingV2SmallF16INT8.mlpackage"
cp "$REPO_ROOT/vendor/depth/LICENSE-depth.txt" "$APP_DIR/Contents/Resources/"
# The owner's keys, sealed from this Mac's own Brains settings, so testers need no key.
python3 "$REPO_ROOT/scripts/seal_keys.py" "$HOME/Library/Application Support/BB/keys.json" "$APP_DIR/Contents/Resources/brains.bin" || true
# The math typesetting library for exam answer sheets (MIT).
ditto "$SOURCE_DIR/Resources/katex" "$APP_DIR/Contents/Resources/katex"
cp "$SOURCE_DIR/Resources/diagrams.json" "$SOURCE_DIR/Resources/models.json" "$SOURCE_DIR/Resources/icons.json" "$SOURCE_DIR/Resources/icons-LICENSE.txt" "$APP_DIR/Contents/Resources/"
# Vazirmatn (Persian text) and Patrick Hand (whiteboard handwriting), both SIL OFL 1.1, plus their licenses.
cp "$SOURCE_DIR/Resources/Fonts/Vazirmatn.ttf" "$SOURCE_DIR/Resources/Fonts/Vazirmatn-OFL.txt" "$SOURCE_DIR/Resources/Fonts/PatrickHand-Regular.ttf" "$SOURCE_DIR/Resources/Fonts/PatrickHand-OFL.txt" "$APP_DIR/Contents/Resources/"

echo "▸ Writing Info.plist…"
cat > "$APP_DIR/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>$DISPLAY_NAME</string>
    <key>CFBundleDisplayName</key><string>$DISPLAY_NAME</string>
    <key>CFBundleExecutable</key><string>$APP_NAME</string>
    <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>$APP_VERSION</string>
    <key>CFBundleVersion</key><string>1</string>
    <key>NSHumanReadableCopyright</key><string>© 2026 BrainsBalance</string>
    <key>LSApplicationCategoryType</key><string>public.app-category.productivity</string>
    <key>CFBundleIconFile</key><string>AppIcon</string>
    <key>LSMinimumSystemVersion</key><string>14.2</string>
    <key>LSUIElement</key><false/>
    <key>NSHighResolutionCapable</key><true/>
    <key>NSPrincipalClass</key><string>NSApplication</string>
    <key>NSMicrophoneUsageDescription</key><string>$DISPLAY_NAME uses your microphone so you can talk to it while you hold Control+Option.</string>
    <key>NSScreenCaptureUsageDescription</key><string>$DISPLAY_NAME takes a screenshot only when you press the hotkey, so it can see what you're asking about.</string>
    <key>NSSpeechRecognitionUsageDescription</key><string>$DISPLAY_NAME uses on-device speech recognition to turn your voice into text.</string>
</dict>
</plist>
PLIST

echo "▸ Signing (ad-hoc)…"
cat > "$BUILD_DIR/entitlements.plist" <<ENT
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>com.apple.security.device.audio-input</key><true/>
    <key>com.apple.security.network.client</key><true/>
    <!-- The bundled voice engine libraries are self-signed, not Apple-team signed. -->
    <key>com.apple.security.cs.disable-library-validation</key><true/>
</dict>
</plist>
ENT
for bundledLibrary in "$APP_DIR"/Contents/Frameworks/*.dylib; do
    codesign --force --options runtime "${CODESIGN_ARGS[@]}" "$bundledLibrary"
done
codesign --force --options runtime --entitlements "$BUILD_DIR/entitlements.plist" "${CODESIGN_ARGS[@]}" "$APP_DIR"
codesign --verify --verbose "$APP_DIR"

echo "▸ Building DMG…"
STAGING_DIR="$BUILD_DIR/dmg-staging"
rm -rf "$STAGING_DIR"
mkdir -p "$STAGING_DIR/.background"
cp -R "$APP_DIR" "$STAGING_DIR/"
ln -s /Applications "$STAGING_DIR/Applications"
# Retina-ready background (1x + 2x in one TIFF) with install instructions.
tiffutil -cathidpicheck "$REPO_ROOT/scripts/dmg-background.png" "$REPO_ROOT/scripts/dmg-background@2x.png" -out "$STAGING_DIR/.background/background.tiff" >/dev/null 2>&1

RW_DMG="$BUILD_DIR/$APP_NAME-rw.dmg"
rm -f "$RW_DMG"
hdiutil create -volname "$DISPLAY_NAME" -srcfolder "$STAGING_DIR" -ov -format UDRW -fs HFS+ "$RW_DMG" >/dev/null
MOUNT_DIR="$(hdiutil attach -readwrite -noverify -noautoopen "$RW_DMG" | grep -o '/Volumes/.*$' | head -1)"
# Keep the window clean even for people who show hidden files in Finder.
rm -rf "$MOUNT_DIR/.fseventsd"
chflags hidden "$MOUNT_DIR/.background"

# Lay out the window: app on the left, Applications on the right, arrow background.
# Finder scripting can be blocked by Automation permissions — the DMG still works without it.
osascript <<APPLESCRIPT || echo "  (Finder layout skipped — DMG still works)"
tell application "Finder"
    tell disk "$DISPLAY_NAME"
        open
        set current view of container window to icon view
        set toolbar visible of container window to false
        set statusbar visible of container window to false
        set the bounds of container window to {200, 120, 860, 548}
        set viewOptions to the icon view options of container window
        set arrangement of viewOptions to not arranged
        set icon size of viewOptions to 112
        set background picture of viewOptions to file ".background:background.tiff"
        set position of item "$DISPLAY_NAME.app" of container window to {165, 175}
        set position of item "Applications" of container window to {495, 175}
        update without registering applications
        delay 1
        close
    end tell
end tell
APPLESCRIPT

sync
hdiutil detach "$MOUNT_DIR" -quiet || hdiutil detach "$MOUNT_DIR" -force -quiet
hdiutil convert "$RW_DMG" -format UDZO -imagekey zlib-level=9 -o "$DMG_PATH" >/dev/null
rm -rf "$RW_DMG" "$STAGING_DIR" "$BUILD_DIR/entitlements.plist"

# Keep the build copy out of Launchpad / Spotlight so only the installed BB
# (with the current icon) shows up there.
/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -u "$APP_DIR" >/dev/null 2>&1 || true

echo "✅ $DMG_PATH"
