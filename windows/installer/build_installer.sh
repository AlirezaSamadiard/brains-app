#!/bin/bash
# Builds BB for Windows on any machine with the .NET 10 SDK and NSIS (makensis):
#   ./installer/build_installer.sh          → dist/BB-Setup.exe       (web edition, downloads models on first run)
#   FULL=1 ./installer/build_installer.sh   → dist/BB-Full-Setup.exe  (speech engine + voices inside)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/Directory.Build.props")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"

echo "▸ BB for Windows $VERSION"
"$ROOT/installer/fetch_vendor.sh" >/dev/null
[ -f "$ROOT/installer/redist/vc_redist.x64.exe" ] || { mkdir -p "$ROOT/installer/redist"; curl -sSL -o "$ROOT/installer/redist/vc_redist.x64.exe" https://aka.ms/vs/17/release/vc_redist.x64.exe; }

echo "▸ Tests…"
"$DOTNET" test "$ROOT/src/BB.Tests" --nologo -v quiet

echo "▸ Publishing (self-contained, win-x64)…"
rm -rf "$ROOT/dist/win-x64"
# The owner's keys, sealed from this Mac's own Brains settings, so testers need no key.
rm -f "$ROOT/vendor/brains.bin"
python3 "$ROOT/../BB/scripts/seal_keys.py" "$HOME/Library/Application Support/BB/keys.json" "$ROOT/vendor/brains.bin" || true
"$DOTNET" publish "$ROOT/src/BB.Windows" -c Release -r win-x64 --self-contained true -p:DebugType=none -o "$ROOT/dist/win-x64" --nologo -v quiet
cp "$ROOT/THIRD-PARTY-NOTICES.txt" "$ROOT/dist/win-x64/"

echo "▸ Building installer…"
cd "$ROOT/installer"
if [ "${FULL:-0}" = "1" ]; then
    BB_SUPPORT="${BB_SUPPORT:-$HOME/Library/Application Support/BB}"
    STAGE="$ROOT/dist/full-stage"
    rm -rf "$STAGE"; mkdir -p "$STAGE/Models" "$STAGE/Voices"
    cp "$BB_SUPPORT/models/ggml-large-v3-turbo-q5_0.bin" "$STAGE/Models/"
    cp -R "$BB_SUPPORT/voices/kokoro-en-v0_19" "$BB_SUPPORT/voices/vits-piper-fa_IR-gyro-medium-int8" "$STAGE/Voices/"
    LC_ALL=en_US.UTF-8 makensis -V2 -DVERSION="$VERSION" -DSOURCE_DIR="$ROOT/dist/win-x64" -DOUTPUT="$ROOT/dist/BB-Full-Setup.exe" -DFULL=1 -DMODELS_DIR="$STAGE/Models" -DVOICES_DIR="$STAGE/Voices" BB.nsi
    rm -rf "$STAGE"
    echo "✅ $ROOT/dist/BB-Full-Setup.exe"
else
    LC_ALL=en_US.UTF-8 makensis -V2 -DVERSION="$VERSION" -DSOURCE_DIR="$ROOT/dist/win-x64" -DOUTPUT="$ROOT/dist/BB-Setup.exe" BB.nsi
    echo "✅ $ROOT/dist/BB-Setup.exe"
fi
