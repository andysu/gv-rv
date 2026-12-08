#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
RID="${RID:-osx-x64}"
CONFIGURATION="${CONFIGURATION:-Release}"
SKIP_PUBLISH="${SKIP_PUBLISH:-0}"
FFMPEG_LIB_DIR="${FFMPEG_LIB_DIR:-}"

if [[ -z "$FFMPEG_LIB_DIR" ]]; then
  if [[ -d "/usr/local/ffmpeg-9.1/lib" ]]; then
    FFMPEG_LIB_DIR="/usr/local/ffmpeg-9.1/lib"
  elif [[ -d "/opt/homebrew/lib" ]]; then
    FFMPEG_LIB_DIR="/opt/homebrew/lib"
  else
    FFMPEG_LIB_DIR="/usr/local/lib"
  fi
fi

VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT_DIR/Directory.Build.props" | head -n 1 | tr -d '[:space:]')"
VERSION="${VERSION:-1.0.0}"

PUBLISH_DIR="$ROOT_DIR/dist/release/$RID/gv-rv"
OUT_DIR="$ROOT_DIR/dist/macos"
APP_DIR="$OUT_DIR/gv-rv.app"
CONTENTS_DIR="$APP_DIR/Contents"
MACOS_DIR="$CONTENTS_DIR/MacOS"
RESOURCES_DIR="$CONTENTS_DIR/Resources"
FFMPEG_OUT_DIR="$MACOS_DIR/ffmpeg"
DMG_STAGING="$OUT_DIR/dmg-staging"
DMG_PATH="$OUT_DIR/gv-rv-v${VERSION}-${RID}.dmg"

if [[ "$SKIP_PUBLISH" != "1" ]]; then
  AVALONIA_TELEMETRY_OPTOUT=1 dotnet publish "$ROOT_DIR/gv-rv.Avalonia/gv-rv.Avalonia.csproj" \
    --disable-build-servers \
    -c "$CONFIGURATION" \
    -r "$RID" \
    --self-contained true \
    -p:DebugType=none \
    -p:DebugSymbols=false \
    -o "$PUBLISH_DIR" \
    -p:UseSharedCompilation=false \
    -nodeReuse:false
fi

if [[ ! -f "$PUBLISH_DIR/gv-rv" ]]; then
  echo "Published binary not found at $PUBLISH_DIR/gv-rv" >&2
  exit 1
fi

rm -rf "$APP_DIR" "$DMG_STAGING" "$DMG_PATH"
mkdir -p "$MACOS_DIR" "$RESOURCES_DIR" "$FFMPEG_OUT_DIR"

cp -R "$PUBLISH_DIR/"* "$MACOS_DIR/"
chmod +x "$MACOS_DIR/gv-rv"

cp "$ROOT_DIR/packaging/macos/Info.plist" "$CONTENTS_DIR/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $VERSION" "$CONTENTS_DIR/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $VERSION" "$CONTENTS_DIR/Info.plist"
cp "$ROOT_DIR/packaging/macos/gv-rv.icns" "$RESOURCES_DIR/gv-rv.icns"

# Copy FFmpeg shared libraries needed by gv-rv.Media.FFmpeg (plus libswresample used by libavcodec).
for base in libavcodec libavutil libswscale libswresample; do
  src="$(find "$FFMPEG_LIB_DIR" -maxdepth 1 \( -type f -o -type l \) -name "${base}.[0-9]*.dylib" | grep -vE '\.[0-9]+\.[0-9]+\.[0-9]+\.dylib$' | head -n 1 || true)"
  if [[ -z "$src" ]]; then
    src="$(find "$FFMPEG_LIB_DIR" -maxdepth 1 \( -type f -o -type l \) -name "${base}.*.dylib" | head -n 1 || true)"
  fi
  if [[ -z "$src" ]]; then
    echo "Missing FFmpeg library ${base}.*.dylib in $FFMPEG_LIB_DIR" >&2
    exit 1
  fi
  # Resolve symlinks so the .app bundle contains self-contained real files.
  cp -L "$src" "$FFMPEG_OUT_DIR/$(basename "$src")"
  chmod 755 "$FFMPEG_OUT_DIR/$(basename "$src")"
done

# Rewrite FFmpeg inter-library paths to @loader_path so the bundle does not depend on /usr/local/ffmpeg-9.1.
for lib in "$FFMPEG_OUT_DIR"/*.dylib; do
  lib_name="$(basename "$lib")"
  install_name_tool -id "@loader_path/$lib_name" "$lib"
  while IFS= read -r dep; do
    dep_name="$(basename "$dep")"
    if [[ -f "$FFMPEG_OUT_DIR/$dep_name" && "$dep" != "@loader_path/$dep_name" ]]; then
      install_name_tool -change "$dep" "@loader_path/$dep_name" "$lib"
    fi
  done < <(otool -L "$lib" | tail -n +2 | awk '{print $1}')
done

codesign --force --deep --sign - "$APP_DIR"

mkdir -p "$DMG_STAGING"
cp -R "$APP_DIR" "$DMG_STAGING/"
ln -s /Applications "$DMG_STAGING/Applications"

hdiutil create -volname "gv-rv $VERSION" -srcfolder "$DMG_STAGING" -ov -format UDZO "$DMG_PATH" >/dev/null
rm -rf "$DMG_STAGING"

echo "Created app: $APP_DIR"
echo "Created dmg: $DMG_PATH"
