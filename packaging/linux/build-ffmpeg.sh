#!/usr/bin/env bash
# Builds the minimal FFmpeg shared libraries that go into the AppImage (packaging/linux/package-appimage.sh):
# libavcodec (decoders h264 and mpeg4), libavutil and libswscale, LGPL, without programs and external libraries.
# The build runs in a podman container with Ubuntu 22.04 (glibc 2.35), so the libraries also load on older
# distributions than the build machine. Result: dist/ffmpeg/linux-x64/ (libraries, licence, source note).
#
# Usage: packaging/linux/build-ffmpeg.sh
# Needs: podman, curl; network access for the FFmpeg source and the container packages.
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
FFMPEG_VERSION="9.1"
# SHA-256 of ffmpeg-9.1.tar.xz; the tarball signature was checked against the FFmpeg release signing key.
FFMPEG_SHA256="1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433"
FFMPEG_URL="https://ffmpeg.org/releases/ffmpeg-${FFMPEG_VERSION}.tar.xz"
# Ubuntu 22.04 (amd64), pinned by digest so a rebuild uses the same base system.
IMAGE="${IMAGE:-docker.io/library/ubuntu:22.04@sha256:b682e31336cc8e0a73ed91ab32b7a95e32591c5ff09994490a20accf9b3600f9}"
JOBS="${JOBS:-$(nproc)}"

case "$(uname -m)" in
  x86_64) RID="linux-x64" ;;
  *)
    echo "Only linux-x64 is built for now (this machine: $(uname -m))." >&2
    exit 1
    ;;
esac

CACHE_DIR="$ROOT_DIR/dist/ffmpeg/cache"
OUT_DIR="$ROOT_DIR/dist/ffmpeg/$RID"
TARBALL="$CACHE_DIR/ffmpeg-${FFMPEG_VERSION}.tar.xz"

if ! command -v podman >/dev/null 2>&1; then
  echo "podman is required (sudo dnf install podman)." >&2
  exit 1
fi

mkdir -p "$CACHE_DIR"
if [[ ! -f "$TARBALL" ]] || ! echo "$FFMPEG_SHA256  $TARBALL" | sha256sum -c --status; then
  echo "Downloading $FFMPEG_URL..."
  curl -fL "$FFMPEG_URL" -o "$TARBALL.part"
  mv -f "$TARBALL.part" "$TARBALL"
fi

if ! echo "$FFMPEG_SHA256  $TARBALL" | sha256sum -c --status; then
  echo "Checksum mismatch for $TARBALL; delete it and run again." >&2
  exit 1
fi

# Build into a new folder and replace OUT_DIR only after success, so a failed build keeps the previous result.
BUILD_DIR="$(mktemp -d "$ROOT_DIR/dist/ffmpeg/.build-$RID.XXXXXX")"
trap 'rm -rf "$BUILD_DIR"' EXIT

CONFIGURE_FLAGS=(
  --prefix=/build/install
  --enable-shared --disable-static --enable-pic
  --disable-programs --disable-doc
  --disable-autodetect --disable-network
  --disable-everything
  --enable-decoder=h264 --enable-decoder=mpeg4
  --disable-avformat --disable-avdevice --disable-avfilter --disable-swresample
)

# The container gets the tarball read-only and writes only into OUT_DIR.
podman run --rm \
  -v "$TARBALL:/src/ffmpeg.tar.xz:ro,Z" \
  -v "$BUILD_DIR:/out:Z" \
  -e JOBS="$JOBS" \
  "$IMAGE" bash -euo pipefail -c '
    export DEBIAN_FRONTEND=noninteractive
    apt-get update -qq
    apt-get install -y -qq --no-install-recommends build-essential nasm pkg-config xz-utils patchelf >/dev/null
    mkdir -p /build/src
    tar -xJf /src/ffmpeg.tar.xz -C /build/src --strip-components=1
    cd /build/src
    ./configure '"${CONFIGURE_FLAGS[*]}"' >/build/configure.log || { tail -40 /build/configure.log; exit 1; }
    make -j"$JOBS" >/build/make.log 2>&1 || { tail -40 /build/make.log; exit 1; }
    make install >/dev/null
    for lib in libavcodec.so.63 libavutil.so.61 libswscale.so.10; do
      cp -L "/build/install/lib/$lib" "/out/$lib"
      # libavcodec and libswscale find libavutil in the same folder.
      patchelf --set-rpath "\$ORIGIN" "/out/$lib"
      strip --strip-unneeded "/out/$lib"
    done
    cp COPYING.LGPLv2.1 /out/
    cp LICENSE.md /out/FFMPEG-LICENSE.md
    ldd --version | sed -n 1p > /out/glibc.txt
  '

{
  echo "FFmpeg ${FFMPEG_VERSION} (LGPL 2.1 or later), shared libraries built by packaging/linux/build-ffmpeg.sh."
  echo "Source: ${FFMPEG_URL}"
  echo "SHA-256: ${FFMPEG_SHA256}"
  echo "Configure: ${CONFIGURE_FLAGS[*]}"
  echo "Built in: ${IMAGE} ($(cat "$BUILD_DIR/glibc.txt"))"
} > "$BUILD_DIR/FFMPEG-SOURCE.txt"
rm -f "$BUILD_DIR/glibc.txt"

for file in libavcodec.so.63 libavutil.so.61 libswscale.so.10 COPYING.LGPLv2.1 FFMPEG-LICENSE.md FFMPEG-SOURCE.txt; do
  if [[ ! -s "$BUILD_DIR/$file" ]]; then
    echo "FFmpeg build is incomplete: $file is missing." >&2
    exit 1
  fi
done

chmod 755 "$BUILD_DIR"
rm -rf "$OUT_DIR"
mv "$BUILD_DIR" "$OUT_DIR"
trap - EXIT

echo "FFmpeg libraries: $OUT_DIR"
ls -1 "$OUT_DIR"
