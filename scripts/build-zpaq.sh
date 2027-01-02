#!/usr/bin/env bash
#
# Builds a statically linked zpaq, the journaling archiver of Matt Mahoney and
# the reference implementation of the ZPAQ format.
#
#   bash scripts/build-zpaq.sh <target>
#
# Targets: linux-x64 | linux-arm64 | win-x64 | osx-arm64
#
# The last release of zpaq has Windows binaries only, so every target is built
# from a commit of its repository, the one of tag ZPAQ_VERSION. The build fails
# when zpaq.cpp does not have that version.
#
# The sources are compiled here rather than with the Makefile, which neither
# cross-compiles nor links statically, and compiles for the processor of the
# build machine (-march=native). zpaq has no dependency: libzpaq is a file of
# the repository, with a copy of divsufsort.
#
# win-x64 is cross-compiled from Linux with llvm-mingw; point LLVM_MINGW_ROOT at
# the extracted toolchain. Every other target builds natively.
#
# ZPAQ_COMMIT and ZPAQ_VERSION come from the environment (see
# .github/workflows/ci.yml).
#
# Kept bash 3.2 compatible -- see scripts/build-ffmpeg.sh.

set -eo pipefail

TARGET="$1"
case "$TARGET" in
  linux-x64|linux-arm64|win-x64|osx-arm64) ;;
  *) echo "usage: $0 <linux-x64|linux-arm64|win-x64|osx-arm64>" >&2; exit 2 ;;
esac
for name in ZPAQ_COMMIT ZPAQ_VERSION; do
  eval "value=\${$name}"
  [ -n "$value" ] || { echo "$name is not set" >&2; exit 2; }
done

WORKDIR="$(pwd)"
SRCDIR="$WORKDIR/zpaq-src"
SOURCE="$SRCDIR/zpaq-$ZPAQ_COMMIT"

mkdir -p "$SRCDIR"

# ---------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------

msg() { printf '\n\033[1;34m==> %s\033[0m\n' "$*"; }

# Download with retries, then verify the archive really is an archive.
download() {
  url="$1"
  out="$2"
  attempt=1
  while [ "$attempt" -le 5 ]; do
    rm -f "$out"
    if curl -fsSL --retry 2 --connect-timeout 30 "$url" -o "$out"; then
      tar -tzf "$out" >/dev/null 2>&1 && return 0
      echo "downloaded file is not a valid archive: $url" >&2
    fi
    echo "download attempt $attempt failed: $url" >&2
    attempt=$((attempt + 1))
    sleep $((2 * attempt))
  done
  echo "failed to download $url after 5 attempts" >&2
  return 1
}

# ---------------------------------------------------------------------------
# Target configuration
# ---------------------------------------------------------------------------

EXE=""
STRIP="strip"

# - -Dunix: not Windows.
# - -DNOJIT: without it, libzpaq translates the ZPAQL programs of the archives to
#   x86 machine code. The other processors interpret them, which is slower.
case "$TARGET" in
  linux-*)
    # Same compiler as the other builds.
    CXX=clang++
    DEFINES="-Dunix"
    [ "$TARGET" = "linux-x64" ] || DEFINES="$DEFINES -DNOJIT"
    # The default stack of a musl thread is 128 KiB, and zpaq compresses in
    # threads it creates with the default size: give them the 8 MiB they have
    # with glibc. musl reads the size from the PT_GNU_STACK header.
    LDFLAGS="-static -pthread -Wl,-z,stack-size=8388608"
    ;;
  win-x64)
    EXE=".exe"
    [ -n "$LLVM_MINGW_ROOT" ] || { echo "LLVM_MINGW_ROOT must be set for $TARGET" >&2; exit 2; }
    export PATH="$LLVM_MINGW_ROOT/bin:$PATH"
    CXX=x86_64-w64-mingw32-clang++
    STRIP=x86_64-w64-mingw32-strip
    DEFINES=""
    # Links libc++ and libunwind statically.
    LDFLAGS="-static"
    ;;
  osx-arm64)
    # macOS has no static libSystem: the goal here is "no non-system dylibs".
    CXX=clang++
    DEFINES="-Dunix -DNOJIT"
    LDFLAGS="-pthread"
    STRIP="strip -x"
    export MACOSX_DEPLOYMENT_TARGET="${MACOSX_DEPLOYMENT_TARGET:-11.0}"
    ;;
esac

# ---------------------------------------------------------------------------
# zpaq
# ---------------------------------------------------------------------------

if [ ! -d "$SOURCE" ]; then
  msg "fetching zpaq $ZPAQ_COMMIT"
  download "https://github.com/zpaq/zpaq/archive/$ZPAQ_COMMIT.tar.gz" \
           "$SRCDIR/zpaq-$ZPAQ_COMMIT.tar.gz"
  ( cd "$SRCDIR" && tar -xzf "zpaq-$ZPAQ_COMMIT.tar.gz" )
fi
[ -f "$SOURCE/zpaq.cpp" ] || { echo "expected source directory $SOURCE not found" >&2; exit 1; }

version="$(sed -n 's/^#define ZPAQ_VERSION "\(.*\)".*/\1/p' "$SOURCE/zpaq.cpp" | tr -d '\r')"
[ "$version" = "$ZPAQ_VERSION" ] || {
  echo "zpaq.cpp of $ZPAQ_COMMIT has version '$version', and ZPAQ_VERSION is $ZPAQ_VERSION" >&2
  exit 1
}

# -O3 as the Makefile, and:
# - -fno-strict-aliasing and -fwrapv: the code, written for the GCC of 2016,
#   casts between pointer types and lets signed integers overflow.
# - -fsigned-char: char is unsigned on Linux arm64, and signed everywhere else.
CXXFLAGS="-O3 -w -fno-strict-aliasing -fwrapv -fsigned-char"

msg "building zpaq $ZPAQ_VERSION ($ZPAQ_COMMIT) for $TARGET"
OUTPUT="$WORKDIR/zpaq-$TARGET$EXE"
$CXX $CXXFLAGS $DEFINES "$SOURCE/zpaq.cpp" "$SOURCE/libzpaq.cpp" -o "$OUTPUT" $LDFLAGS

msg "stripping"
$STRIP "$OUTPUT"
chmod +x "$OUTPUT"

ls -lh "$OUTPUT"
msg "built zpaq for $TARGET"
