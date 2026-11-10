#!/bin/bash
# Downloads the native engines BB for Windows bundles:
#   • whisper.cpp's official Windows build (whisper-server.exe + ggml DLLs, MIT)
#   • Tesseract "fas" (Persian) data from tessdata_fast (Apache-2.0)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WHISPER_RELEASE="b5454"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

mkdir -p "$ROOT/vendor/whisper/win-x64" "$ROOT/vendor/tesseract/tessdata"
if [ ! -f "$ROOT/vendor/whisper/win-x64/whisper-server.exe" ]; then
    curl -sSL -o "$TMP/whisper.zip" "https://github.com/ggml-org/whisper.cpp/releases/download/$WHISPER_RELEASE/whisper-bin-x64.zip"
    unzip -q "$TMP/whisper.zip" -d "$TMP/whisper"
    for file in whisper-server.exe whisper.dll ggml.dll ggml-base.dll; do cp "$TMP/whisper/Release/$file" "$ROOT/vendor/whisper/win-x64/"; done
    cp "$TMP"/whisper/Release/ggml-cpu-*.dll "$ROOT/vendor/whisper/win-x64/"
    curl -sSL -o "$ROOT/vendor/whisper/win-x64/LICENSE-whisper.cpp.txt" https://raw.githubusercontent.com/ggml-org/whisper.cpp/master/LICENSE
fi
if [ ! -f "$ROOT/vendor/tesseract/tessdata/fas.traineddata" ]; then
    curl -sSL -o "$ROOT/vendor/tesseract/tessdata/fas.traineddata" https://github.com/tesseract-ocr/tessdata_fast/raw/main/fas.traineddata
fi
ls -la "$ROOT/vendor/whisper/win-x64" "$ROOT/vendor/tesseract/tessdata"
