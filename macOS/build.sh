#!/bin/bash
# Builds App-macOS/Faemyr.app with Xcode Command Line Tools only (no Xcode, no .NET).
# Usage: bash macOS/build.sh [--debug]
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CONFIGURATION=release
[[ "${1:-}" == "--debug" ]] && CONFIGURATION=debug
OUTPUT="$ROOT/App-macOS"
BUILD="$ROOT/macOS/.build"
mkdir -p "$OUTPUT" "$BUILD"
# The repo may live in an iCloud-synced Documents folder; rebuilding the bundle there makes iCloud keep
# conflict copies ("Faemyr 2.app", …) that show up as extra apps. Keep build outputs out of sync.
xattr -w 'com.apple.fileprovider.ignore#P' 1 "$OUTPUT" 2>/dev/null || true
xattr -w 'com.apple.fileprovider.ignore#P' 1 "$BUILD" 2>/dev/null || true

# Keep the shared assets identical to the Windows build.
cp "$ROOT/Source/Assets/en.json" "$ROOT/macOS/Sources/FaemyrCore/Resources/en.json"
cp "$ROOT/Source/Assets/Icons/"*.svg "$ROOT/macOS/Sources/FaemyrCore/Resources/Icons/"

ARGS=(--package-path "$ROOT/macOS" --build-system native --configuration "$CONFIGURATION" --product Faemyr)
swift build "${ARGS[@]}"
BIN="$(swift build "${ARGS[@]}" --show-bin-path)"

STAGE="$(mktemp -d "${TMPDIR:-/tmp}/faemyr-build.XXXXXX")"
trap 'rm -rf "$STAGE"' EXIT
APP="$STAGE/Faemyr.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
ditto --norsrc --noextattr "$BIN/Faemyr" "$APP/Contents/MacOS/Faemyr"
ditto --norsrc --noextattr "$BIN/Faemyr_FaemyrCore.bundle" "$APP/Contents/Resources/Faemyr_FaemyrCore.bundle"
cp "$ROOT/macOS/Info.plist" "$APP/Contents/Info.plist"
printf 'APPL????' > "$APP/Contents/PkgInfo"

ICONSET="$BUILD/Faemyr.iconset"; rm -rf "$ICONSET"; mkdir -p "$ICONSET"
# Prefer the full-resolution Icon/Faemyr.png (restored in 0.10.54); fall back to the largest PNG frame of
# the Windows .ico if the PNG cannot be decoded. The artwork is placed on the macOS icon grid
# (824 px centred on a 1024 px canvas).
MASTER="$BUILD/icon-master.png"
if sips -g pixelWidth "$ROOT/Icon/Faemyr.png" >/dev/null 2>&1 && sips -s format png "$ROOT/Icon/Faemyr.png" --out "$BUILD/icon-ico.png" >/dev/null 2>&1; then :; else
python3 - "$ROOT/Icon/Faemyr.ico" "$BUILD/icon-ico.png" <<'PY'
import struct, sys
d = open(sys.argv[1], 'rb').read(); n = struct.unpack('<H', d[4:6])[0]
best = max((struct.unpack('<BBBBHHII', d[6 + 16*i:22 + 16*i]) for i in range(n)), key=lambda e: (e[0] or 256))
open(sys.argv[2], 'wb').write(d[best[7]:best[7] + best[6]])
PY
fi
sips -s format png -z 824 824 "$BUILD/icon-ico.png" --out "$MASTER" >/dev/null
sips -p 1024 1024 "$MASTER" --out "$MASTER" >/dev/null
for SIZE in 16 32 128 256 512; do
  sips -s format png -z $SIZE $SIZE "$MASTER" --out "$ICONSET/icon_${SIZE}x${SIZE}.png" >/dev/null
  sips -s format png -z $((SIZE*2)) $((SIZE*2)) "$MASTER" --out "$ICONSET/icon_${SIZE}x${SIZE}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/Faemyr.icns"

# Faemyr licence and the macOS third-party notices (shown in Settings → Bakım).
cp "$ROOT/LICENSE.md" "$APP/Contents/Resources/LICENSE.txt"
cp "$ROOT/macOS/THIRD-PARTY-NOTICES-macOS.md" "$APP/Contents/Resources/THIRD-PARTY-NOTICES.txt"

# Optional FFmpeg helpers for Ogg/Opus/APE/WavPack/DSD (FAEMYR_AUDIO_HELPERS=/dir with ffmpeg + ffprobe and
# FFmpeg-build.txt describing the exact version and configuration). LGPL: the licence text, the build notes and the
# source offer must travel with the binaries, so a package without them is refused.
if [[ -n "${FAEMYR_AUDIO_HELPERS:-}" ]]; then
  for NEED in "$FAEMYR_AUDIO_HELPERS/FFmpeg-build.txt" "$ROOT/licenses/FFmpeg-LGPL-2.1.txt" "$ROOT/licenses/FFmpeg-LICENSE.md"; do
    if [[ ! -s "$NEED" ]]; then echo "Hata: FFmpeg yardımcıları için gereken lisans/derleme dosyası yok: $NEED" >&2; exit 1; fi
  done
  mkdir -p "$APP/Contents/Helpers" "$APP/Contents/Resources/licenses"
  for TOOL in ffmpeg ffprobe; do ditto --norsrc --noextattr "$FAEMYR_AUDIO_HELPERS/$TOOL" "$APP/Contents/Helpers/$TOOL"; done
  cp "$ROOT/licenses/FFmpeg-LGPL-2.1.txt" "$ROOT/licenses/FFmpeg-LICENSE.md" "$APP/Contents/Resources/licenses/"
  cp "$FAEMYR_AUDIO_HELPERS/FFmpeg-build.txt" "$APP/Contents/Resources/licenses/FFmpeg-build.txt"
fi

xattr -cr "$APP"
# A stable signing identity keeps the designated requirement (bundle id + certificate) the same across
# builds and updates, so macOS remembers folder permissions. Ad-hoc signatures are tied to the binary's
# hash: every build looks like a new app and the permission prompt returns.
IDENTITY="${FAEMYR_SIGN_IDENTITY:-}"
if [ -z "$IDENTITY" ] && security find-certificate -c "Faemyr Code Signing" >/dev/null 2>&1; then IDENTITY="Faemyr Code Signing"; fi
if [ -z "$IDENTITY" ]; then
  IDENTITY="-"
  echo "Uyarı: 'Faemyr Code Signing' sertifikası bulunamadı; ad-hoc imzalanıyor. macOS izinleri her derlemede yeniden sorar." >&2
fi
codesign --force --deep --sign "$IDENTITY" "$APP"
codesign -d -r- "$APP" 2>&1 | sed -n 's/^designated => /İmza gereksinimi: /p'
VERSION="$(plutil -extract CFBundleShortVersionString raw -o - "$ROOT/macOS/Info.plist")"
ditto -c -k --norsrc --noextattr --keepParent "$APP" "$OUTPUT/Faemyr-macOS-$(uname -m)-$VERSION.zip"
# Update the bundle in place (same folder identity) so macOS keeps one app entry instead of a new one per build.
mkdir -p "$OUTPUT/Faemyr.app"
rsync -a --delete "$APP/" "$OUTPUT/Faemyr.app/"
/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -f "$OUTPUT/Faemyr.app" 2>/dev/null || true
echo "Hazır: $OUTPUT/Faemyr.app"
