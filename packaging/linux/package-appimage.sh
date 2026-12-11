#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
RID="${RID:-linux-x64}"
CONFIGURATION="${CONFIGURATION:-Release}"
SKIP_PUBLISH="${SKIP_PUBLISH:-0}"
TARGETS="${TARGETS:-gv-rv gv-live}"
APPIMAGETOOL="${APPIMAGETOOL:-appimagetool}"

# Usage: package-appimage.sh [--publish] [gv-rv] [gv-live]
# shellcheck source=../publish-release.sh
source "$ROOT_DIR/packaging/publish-release.sh"
parse_publish_args "$@"

VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT_DIR/Directory.Build.props" | head -n 1 | tr -d '[:space:]')"
VERSION="${VERSION:-1.0.0}"
OUT_DIR="$ROOT_DIR/dist/linux"

if [[ "$PUBLISH" == "1" ]] && ! command -v "$APPIMAGETOOL" >/dev/null 2>&1; then
  echo "--publish needs appimagetool to build the AppImage files." >&2
  exit 1
fi

publish_preflight "$ROOT_DIR" "$VERSION"

case "$RID" in
  linux-x64) APPIMAGE_ARCH="x86_64" ;;
  linux-arm64) APPIMAGE_ARCH="aarch64" ;;
  *) APPIMAGE_ARCH="x86_64" ;;
esac

package_target() {
  local app_name="$1"
  local csproj desktop_src icon_name
  case "$app_name" in
    gv-rv)
      csproj="$ROOT_DIR/gv-rv.Avalonia/gv-rv.Avalonia.csproj"
      desktop_src="$ROOT_DIR/packaging/linux/io.github.andysu.GvRv.desktop"
      icon_name="io.github.andysu.GvRv"
      ;;
    gv-live)
      csproj="$ROOT_DIR/gv-live.Avalonia/gv-live.Avalonia.csproj"
      desktop_src="$ROOT_DIR/packaging/linux/io.github.andysu.GvLive.desktop"
      # Both applications use one icon (Icon= in io.github.andysu.GvLive.desktop).
      icon_name="io.github.andysu.GvRv"
      ;;
    *)
      echo "Unknown target '$app_name' (expected gv-rv or gv-live)" >&2
      exit 1
      ;;
  esac

  local publish_dir="$ROOT_DIR/dist/release/$RID/$app_name"
  local app_dir="$OUT_DIR/${app_name}.AppDir"
  local out_file="$OUT_DIR/${app_name}-v${VERSION}-${RID}.AppImage"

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

  rm -rf "$app_dir" "$out_file"
  mkdir -p "$app_dir/usr/bin" "$app_dir/usr/share/icons/hicolor/256x256/apps"
  cp -R "$publish_dir/"* "$app_dir/usr/bin/"
  chmod +x "$app_dir/usr/bin/$app_name"

  cp "$desktop_src" "$app_dir/${app_name}.desktop"
  cp "$ROOT_DIR/packaging/linux/icons/hicolor/256x256/apps/${icon_name}.png" "$app_dir/${icon_name}.png"
  cp "$ROOT_DIR/packaging/linux/icons/hicolor/256x256/apps/${icon_name}.png" "$app_dir/usr/share/icons/hicolor/256x256/apps/${icon_name}.png"
  ln -sf "${icon_name}.png" "$app_dir/.DirIcon"

  cat > "$app_dir/AppRun" <<EOF
#!/usr/bin/env bash
set -euo pipefail
HERE="\$(cd "\$(dirname "\${BASH_SOURCE[0]}")" && pwd)"
exec "\$HERE/usr/bin/$app_name" "\$@"
EOF
  chmod +x "$app_dir/AppRun"

  if command -v "$APPIMAGETOOL" >/dev/null 2>&1; then
    ARCH="$APPIMAGE_ARCH" "$APPIMAGETOOL" "$app_dir" "$out_file"
    echo "Created AppImage: $out_file"
    publish_add "$out_file"
  else
    echo "Prepared AppDir: $app_dir (install appimagetool to build $out_file)"
  fi
}

for target in $TARGETS; do
  package_target "$target"
done

publish_upload "$VERSION"
