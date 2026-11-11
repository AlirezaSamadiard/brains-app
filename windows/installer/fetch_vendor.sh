#!/bin/bash
# Downloads the native engines BB for Windows bundles:
#   • whisper.cpp's official Windows build (whisper-server.exe + ggml DLLs, MIT)
#   • Tesseract "fas" (Persian) data from tessdata_fast (Apache-2.0)
#   • ffmpeg (gyan.dev "essentials" build, GPLv3) for the agent's video/audio/image edits —
#     run as a separate program; its licence and source link ship next to it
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
mkdir -p "$ROOT/vendor/ffmpeg"
if [ ! -f "$ROOT/vendor/ffmpeg/ffmpeg.exe" ]; then
    curl -sSL -o "$TMP/ffmpeg.zip" "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
    unzip -q "$TMP/ffmpeg.zip" -d "$TMP/ffmpeg"
    cp "$TMP"/ffmpeg/ffmpeg-*/bin/ffmpeg.exe "$ROOT/vendor/ffmpeg/"
    cp "$TMP"/ffmpeg/ffmpeg-*/LICENSE "$ROOT/vendor/ffmpeg/LICENSE-ffmpeg.txt"
    printf 'ffmpeg (https://ffmpeg.org), build from https://www.gyan.dev/ffmpeg/builds/\nLicensed under the GNU GPL v3 (see LICENSE-ffmpeg.txt). Source: https://ffmpeg.org/download.html\n' > "$ROOT/vendor/ffmpeg/README-ffmpeg.txt"
fi
ls -la "$ROOT/vendor/whisper/win-x64" "$ROOT/vendor/tesseract/tessdata" "$ROOT/vendor/ffmpeg"
