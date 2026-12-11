#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
RID="${RID:-osx-x64}"
CONFIGURATION="${CONFIGURATION:-Release}"
SKIP_PUBLISH="${SKIP_PUBLISH:-0}"
FFMPEG_LIB_DIR="${FFMPEG_LIB_DIR:-}"
TARGETS="${TARGETS:-gv-rv gv-live}"

# Usage: package.sh [--publish] [gv-rv] [gv-live]
# shellcheck source=../publish-release.sh
source "$ROOT_DIR/packaging/publish-release.sh"
parse_publish_args "$@"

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
OUT_DIR="$ROOT_DIR/dist/macos"

publish_preflight "$ROOT_DIR" "$VERSION"

package_target() {
  local app_name="$1"
  local csproj bundle_id
  case "$app_name" in
    gv-rv)
      csproj="$ROOT_DIR/gv-rv.Avalonia/gv-rv.Avalonia.csproj"
      bundle_id="io.github.andysu.GvRv"
      ;;
    gv-live)
      csproj="$ROOT_DIR/gv-live.Avalonia/gv-live.Avalonia.csproj"
      bundle_id="io.github.andysu.GvLive"
      ;;
    *)
      echo "Unknown target '$app_name' (expected gv-rv or gv-live)" >&2
      exit 1
      ;;
  esac

  local publish_dir="$ROOT_DIR/dist/release/$RID/$app_name"
  local app_dir="$OUT_DIR/$app_name.app"
  local contents_dir="$app_dir/Contents"
  local macos_dir="$contents_dir/MacOS"
  local resources_dir="$contents_dir/Resources"
  local ffmpeg_out_dir="$macos_dir/ffmpeg"
  local dmg_staging="$OUT_DIR/dmg-staging-$app_name"
  local dmg_path="$OUT_DIR/${app_name}-v${VERSION}-${RID}.dmg"

  if [[ "$SKIP_PUBLISH" != "1" ]]; then
    AVALONIA_TELEMETRY_OPTOUT=1 dotnet publish "$csproj" \
      --disable-build-servers \
      -c "$CONFIGURATION" \
      -r "$RID" \
      --self-contained true \
      -p:DebugType=none \
      -p:DebugSymbols=false \
      -o "$publish_dir" \
      -p:UseSharedCompilation=false \
      -nodeReuse:false
  fi

  if [[ ! -f "$publish_dir/$app_name" ]]; then
    echo "Published binary not found at $publish_dir/$app_name" >&2
    exit 1
  fi

  rm -rf "$app_dir" "$dmg_staging" "$dmg_path"
  mkdir -p "$macos_dir" "$resources_dir" "$ffmpeg_out_dir"

  cp -R "$publish_dir/"* "$macos_dir/"
  chmod +x "$macos_dir/$app_name"

  cp "$ROOT_DIR/packaging/macos/Info.plist" "$contents_dir/Info.plist"
  /usr/libexec/PlistBuddy -c "Set :CFBundleDisplayName $app_name" "$contents_dir/Info.plist"
  /usr/libexec/PlistBuddy -c "Set :CFBundleExecutable $app_name" "$contents_dir/Info.plist"
  /usr/libexec/PlistBuddy -c "Set :CFBundleName $app_name" "$contents_dir/Info.plist"
  /usr/libexec/PlistBuddy -c "Set :CFBundleIdentifier $bundle_id" "$contents_dir/Info.plist"
  /usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $VERSION" "$contents_dir/Info.plist"
  /usr/libexec/PlistBuddy -c "Set :CFBundleVersion $VERSION" "$contents_dir/Info.plist"
  cp "$ROOT_DIR/packaging/macos/gv-rv.icns" "$resources_dir/gv-rv.icns"

  for base in libavcodec libavutil libswscale libswresample; do
    local src
    src="$(find "$FFMPEG_LIB_DIR" -maxdepth 1 \( -type f -o -type l \) -name "${base}.[0-9]*.dylib" | grep -vE '\.[0-9]+\.[0-9]+\.[0-9]+\.dylib$' | head -n 1 || true)"
    if [[ -z "$src" ]]; then
      src="$(find "$FFMPEG_LIB_DIR" -maxdepth 1 \( -type f -o -type l \) -name "${base}.*.dylib" | head -n 1 || true)"
    fi
    if [[ -z "$src" ]]; then
      echo "Missing FFmpeg library ${base}.*.dylib in $FFMPEG_LIB_DIR" >&2
      exit 1
    fi
    cp -L "$src" "$ffmpeg_out_dir/$(basename "$src")"
    chmod 755 "$ffmpeg_out_dir/$(basename "$src")"
  done

  for lib in "$ffmpeg_out_dir"/*.dylib; do
    local lib_name
    lib_name="$(basename "$lib")"
    install_name_tool -id "@loader_path/$lib_name" "$lib"
    while IFS= read -r dep; do
      local dep_name
      dep_name="$(basename "$dep")"
      if [[ -f "$ffmpeg_out_dir/$dep_name" && "$dep" != "@loader_path/$dep_name" ]]; then
        install_name_tool -change "$dep" "@loader_path/$dep_name" "$lib"
      fi
    done < <(otool -L "$lib" | tail -n +2 | awk '{print $1}')
  done

  codesign --force --deep --sign - "$app_dir"

  mkdir -p "$dmg_staging"
  cp -R "$app_dir" "$dmg_staging/"
  ln -s /Applications "$dmg_staging/Applications"

  hdiutil create -volname "$app_name $VERSION" -srcfolder "$dmg_staging" -ov -format UDZO "$dmg_path" >/dev/null
  rm -rf "$dmg_staging"

  echo "Created app: $app_dir"
  echo "Created dmg: $dmg_path"
  publish_add "$dmg_path"
}

for target in $TARGETS; do
  package_target "$target"
done

publish_upload "$VERSION"
