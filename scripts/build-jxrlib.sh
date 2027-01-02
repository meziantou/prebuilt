#!/usr/bin/env bash
#
# Builds statically linked JxrEncApp and JxrDecApp, the command-line tools of
# jxrlib, the JPEG XR (ITU-T T.832 | ISO/IEC 29199-2) reference implementation
# of Microsoft.
#
#   bash scripts/build-jxrlib.sh <target>
#
# Targets: linux-x64 | linux-arm64 | win-x64 | osx-arm64
#
# jxrlib has no release tag and publishes no binaries, so every target is built
# from a commit, the one Debian packages. JXRLIB_VERSION is the JXR_VERSION of
# its Makefile, and the build fails when it is not.
#
# The sources are compiled here rather than with the Makefile, which neither
# cross-compiles nor links statically. jxrlib has no dependency.
#
# win-x64 is cross-compiled from Linux with llvm-mingw; point LLVM_MINGW_ROOT at
# the extracted toolchain. Every other target builds natively.
#
# JXRLIB_COMMIT and JXRLIB_VERSION come from the environment (see
# .github/workflows/ci.yml).
#
# Kept bash 3.2 compatible -- see scripts/build-ffmpeg.sh.

set -eo pipefail

# The sources are not UTF-8 (a copyright sign in Latin-1), and the sed of macOS
# rejects such bytes in a UTF-8 locale.
export LC_ALL=C

TARGET="$1"
case "$TARGET" in
  linux-x64|linux-arm64|win-x64|osx-arm64) ;;
  *) echo "usage: $0 <linux-x64|linux-arm64|win-x64|osx-arm64>" >&2; exit 2 ;;
esac
for name in JXRLIB_COMMIT JXRLIB_VERSION; do
  eval "value=\${$name}"
  [ -n "$value" ] || { echo "$name is not set" >&2; exit 2; }
done

WORKDIR="$(pwd)"
SRCDIR="$WORKDIR/jxrlib-src"
SOURCE="$SRCDIR/jxrlib-$JXRLIB_COMMIT"
BUILD="$WORKDIR/build-jxrlib"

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

case "$TARGET" in
  linux-*)
    # Same compiler as the ffmpeg build.
    CC=clang
    EXE_LDFLAGS="-static"
    ;;
  win-x64)
    EXE=".exe"
    [ -n "$LLVM_MINGW_ROOT" ] || { echo "LLVM_MINGW_ROOT must be set for $TARGET" >&2; exit 2; }
    export PATH="$LLVM_MINGW_ROOT/bin:$PATH"
    MINGW_TRIPLE="x86_64-w64-mingw32"
    CC="$MINGW_TRIPLE-clang"
    EXE_LDFLAGS="-static"
    STRIP="$MINGW_TRIPLE-strip"
    ;;
  osx-arm64)
    # macOS has no static libSystem: the goal here is "no non-system dylibs".
    CC=clang
    EXE_LDFLAGS=""
    STRIP="strip -x"
    export MACOSX_DEPLOYMENT_TARGET="${MACOSX_DEPLOYMENT_TARGET:-11.0}"
    ;;
esac

# ---------------------------------------------------------------------------
# jxrlib
# ---------------------------------------------------------------------------

if [ ! -d "$SOURCE" ]; then
  msg "fetching jxrlib $JXRLIB_COMMIT"
  download "https://github.com/4creators/jxrlib/archive/$JXRLIB_COMMIT.tar.gz" \
           "$SRCDIR/jxrlib-$JXRLIB_COMMIT.tar.gz"
  ( cd "$SRCDIR" && tar -xzf "jxrlib-$JXRLIB_COMMIT.tar.gz" )
fi
[ -f "$SOURCE/Makefile" ] || { echo "expected source directory $SOURCE not found" >&2; exit 1; }

version="$(sed -n 's/^JXR_VERSION=//p' "$SOURCE/Makefile")"
[ "$version" = "$JXRLIB_VERSION" ] || {
  echo "the Makefile of $JXRLIB_COMMIT declares version '$version', and JXRLIB_VERSION is $JXRLIB_VERSION" >&2
  exit 1
}

rm -rf "$BUILD"
cp -R "$SOURCE" "$BUILD"
cd "$BUILD"

# ansi.h gives UINTPTR_T 64 bits for __LP64__ only, which the 64-bit Windows
# does not define: the pointers the code aligns would lose their high half.
sed 's/^#if __LP64__/#if defined(__LP64__) || defined(_WIN64)/' image/sys/ansi.h > ansi.h.new
grep -q '_WIN64' ansi.h.new || { echo "image/sys/ansi.h has no __LP64__ test to extend" >&2; exit 1; }
mv ansi.h.new image/sys/ansi.h

# segdec.c calls a function that strcodec.c defines, without declaring it. It has
# the name of a function of the C library of Windows: it gets another one.
for source in image/decode/segdec.c image/sys/strcodec.c; do
  { echo 'unsigned int jxr_byteswap_ulong(unsigned int);'
    sed 's/_byteswap_ulong/jxr_byteswap_ulong/g' "$source"; } > source.new
  mv source.new "$source"
done

# The flags of the Makefile, and:
# - -fno-strict-aliasing and -fwrapv: the code casts between unrelated pointer
#   types and lets signed integers overflow.
# - -ffp-contract=off: no multiplication and addition is fused, so that the
#   floating-point samples are the same on every target.
# - wchar.h: two files use its functions without including it, which current
#   compilers reject.
# - -Wno-incompatible-pointer-types: an error of current compilers, for the
#   void** parameters the allocation functions take.
# - -UWIN32: the portable code on Windows too, not the one for Visual C++.
CFLAGS="-O2 -w -Wno-incompatible-pointer-types -I. -Icommon/include -Iimage/sys -Ijxrgluelib -Ijxrtestlib
  -UWIN32 -D__ANSI__ -DDISABLE_PERF_MEASUREMENT -include wchar.h
  -fno-strict-aliasing -fwrapv -ffp-contract=off"

msg "building jxrlib $JXRLIB_VERSION ($JXRLIB_COMMIT) for $TARGET"
objects=""
for source in \
  image/sys/adapthuff.c image/sys/image.c image/sys/strcodec.c image/sys/strPredQuant.c \
  image/sys/strTransform.c image/sys/perfTimerANSI.c \
  image/decode/decode.c image/decode/postprocess.c image/decode/segdec.c image/decode/strdec.c \
  image/decode/strInvTransform.c image/decode/strPredQuantDec.c image/decode/JXRTranscode.c \
  image/encode/encode.c image/encode/segenc.c image/encode/strenc.c \
  image/encode/strFwdTransform.c image/encode/strPredQuantEnc.c \
  jxrgluelib/JXRGlue.c jxrgluelib/JXRMeta.c jxrgluelib/JXRGluePFC.c jxrgluelib/JXRGlueJxr.c \
  jxrtestlib/JXRTest.c jxrtestlib/JXRTestBmp.c jxrtestlib/JXRTestHdr.c jxrtestlib/JXRTestPnm.c \
  jxrtestlib/JXRTestTif.c jxrtestlib/JXRTestYUV.c; do
  object="$(basename "$source" .c).o"
  $CC $CFLAGS -c "$source" -o "$object"
  objects="$objects $object"
done

for tool in JxrEncApp JxrDecApp; do
  OUTPUT="$WORKDIR/$tool-$TARGET$EXE"
  $CC $CFLAGS "jxrencoderdecoder/$tool.c" $objects -o "$OUTPUT" $EXE_LDFLAGS -lm
  $STRIP "$OUTPUT"
  chmod +x "$OUTPUT"
  ls -lh "$OUTPUT"
done

msg "built JxrEncApp and JxrDecApp for $TARGET"
