#!/usr/bin/env bash
set -euo pipefail

# Build shared FFmpeg libraries locally on macOS (useful on Intel macOS where Homebrew has no bottles).
# Produces self-contained .dylib files without Homebrew liblzma / libX11 dependencies.

FFMPEG_VERSION="${FFMPEG_VERSION:-9.1}"
PREFIX="${PREFIX:-/usr/local/ffmpeg-${FFMPEG_VERSION}}"
JOBS="${JOBS:-$(sysctl -n hw.ncpu 2>/dev/null || echo 4)}"
LINK_USR_LOCAL="${LINK_USR_LOCAL:-1}"

WORK_DIR="$(mktemp -d "${TMPDIR:-/tmp}/ffmpeg-build.XXXXXX")"
cleanup() {
  rm -rf "$WORK_DIR"
}
trap cleanup EXIT

if ! mkdir -p "$PREFIX" 2>/dev/null || [[ ! -w "$PREFIX" ]]; then
  echo "Cannot write to $PREFIX. Run first:" >&2
  echo "  sudo mkdir -p \"$PREFIX\" && sudo chown \"$(whoami):admin\" \"$PREFIX\"" >&2
  exit 1
fi

NASM_DIR=""
if ! command -v nasm >/dev/null 2>&1; then
  CACHED_NASM="$(find "$HOME/Library/Caches/Homebrew/downloads" -maxdepth 1 -type f -name "*--nasm--*.bottle.tar.gz" 2>/dev/null | head -n 1 || true)"
  if [[ -n "$CACHED_NASM" ]]; then
    mkdir -p "$WORK_DIR/nasm-tool"
    tar -xzf "$CACHED_NASM" -C "$WORK_DIR/nasm-tool"
    NASM_BIN="$(find "$WORK_DIR/nasm-tool" -type f -name nasm | head -n 1 || true)"
    if [[ -n "$NASM_BIN" ]]; then
      NASM_DIR="$(dirname "$NASM_BIN")"
      export PATH="$NASM_DIR:$PATH"
    fi
  fi
fi

X86ASM_FLAG=""
if ! command -v nasm >/dev/null 2>&1 && ! command -v yasm >/dev/null 2>&1; then
  echo "Warning: nasm/yasm not found; configuring with --disable-x86asm (slower decoding)." >&2
  X86ASM_FLAG="--disable-x86asm"
fi

TARBALL="$(find "$HOME/Library/Caches/Homebrew/downloads" -maxdepth 1 -type f -name "*--ffmpeg-${FFMPEG_VERSION}.tar.xz" 2>/dev/null | head -n 1 || true)"
if [[ -z "$TARBALL" ]]; then
  TARBALL="$WORK_DIR/ffmpeg-${FFMPEG_VERSION}.tar.xz"
  echo "Downloading ffmpeg-${FFMPEG_VERSION}.tar.xz..."
  curl -fL "https://ffmpeg.org/releases/ffmpeg-${FFMPEG_VERSION}.tar.xz" -o "$TARBALL"
else
  echo "Using cached tarball: $TARBALL"
fi

SRC_DIR="$WORK_DIR/src"
mkdir -p "$SRC_DIR"
tar -xJf "$TARBALL" -C "$SRC_DIR" --strip-components=1

cd "$SRC_DIR"
./configure \
  --prefix="$PREFIX" \
  --enable-shared \
  --disable-static \
  --disable-doc \
  --disable-lzma \
  --disable-xlib \
  $X86ASM_FLAG

make -j"$JOBS"
make install

if [[ "$LINK_USR_LOCAL" == "1" ]]; then
  if [[ -w /usr/local/lib ]]; then
    ln -sf "$PREFIX"/lib/*.dylib /usr/local/lib/
  fi
  if [[ -w /usr/local/bin ]]; then
    ln -sf "$PREFIX/bin/ffmpeg" /usr/local/bin/ffmpeg
    ln -sf "$PREFIX/bin/ffprobe" /usr/local/bin/ffprobe
  fi
fi

echo "Installed FFmpeg ${FFMPEG_VERSION} to ${PREFIX}"
echo "Next: ./packaging/macos/package.sh"
