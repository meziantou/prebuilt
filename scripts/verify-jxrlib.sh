#!/usr/bin/env bash
#
# Verifies JxrEncApp and JxrDecApp, the JPEG XR tools of jxrlib built by
# scripts/build-jxrlib.sh.
#
#   bash scripts/verify-jxrlib.sh <target> [link|run|all]
#
# Targets: linux-x64 | linux-arm64 | win-x64 | osx-arm64
# Modes:
#   link  static-linkage assertions only
#   run   usage assertions plus real encode+decode round-trips (must run on the
#         target platform)
#   all   both (default)
#
# The tools have no version option: the sources are pinned by commit in
# build-jxrlib.sh, which checks the version they declare.
#
# Kept bash 3.2 compatible -- see scripts/build-ffmpeg.sh.

set -eo pipefail

TARGET="$1"
MODE="${2:-all}"
[ -n "$TARGET" ] || { echo "usage: $0 <target> [link|run|all]" >&2; exit 2; }

case "$TARGET" in
  linux-x64|linux-arm64|osx-arm64) EXE="" ;;
  win-x64) EXE=".exe" ;;
  *) echo "unknown target: $TARGET" >&2; exit 2 ;;
esac

ENC="$PWD/JxrEncApp-$TARGET$EXE"
DEC="$PWD/JxrDecApp-$TARGET$EXE"
for bin in "$ENC" "$DEC"; do
  [ -f "$bin" ] || { echo "missing $bin" >&2; exit 1; }
  chmod +x "$bin" 2>/dev/null || true
done

# The test images are written byte by byte with printf.
export LC_ALL=C
# Git Bash on Windows rewrites arguments that look like POSIX paths.
export MSYS_NO_PATHCONV=1
export MSYS2_ARG_CONV_EXCL='*'

msg()  { printf '\n\033[1;34m==> %s\033[0m\n' "$*"; }
fail() { printf '\033[1;31mFAIL: %s\033[0m\n' "$*" >&2; exit 1; }
ok()   { printf '  \033[32mok\033[0m %s\n' "$*"; }
contains() {
  case "$1" in
    *"$2"*) return 0 ;;
    *) return 1 ;;
  esac
}

. "$(dirname "$0")/verify-common.sh"

if [ "$MODE" = link ] || [ "$MODE" = all ]; then
  msg "linkage"
  assert_linkage "$ENC"
  assert_linkage "$DEC"
fi
[ "$MODE" = link ] && exit 0

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cd "$work"

msg "usage"
contains "$("$ENC" 2>&1 || true)" 'JPEG XR Encoder Utility' || fail "JxrEncApp prints no usage"
contains "$("$DEC" 2>&1 || true)" 'JPEG XR Decoder Utility' || fail "JxrDecApp prints no usage"
ok "both tools print their usage"

byte() { printf "\\$(printf '%03o' "$1")"; }
le16() { byte $(($1 & 255)); byte $((($1 >> 8) & 255)); }
le32() { le16 $(($1 & 65535)); le16 $((($1 >> 16) & 65535)); }

# tiff <samples per pixel> <bits per sample> <width> <height>: an uncompressed
# TIFF image of one strip. The fields of 3 samples follow the directory.
tiff() {
  bytes=$(($1 * $2 / 8 * $3 * $4))
  printf 'II'; le16 42; le32 8; le16 10
  data=146
  if [ "$1" -eq 1 ]; then bits=$2; else bits=134; fi
  le16 256; le16 4; le32 1; le32 "$3"
  le16 257; le16 4; le32 1; le32 "$4"
  le16 258; le16 3; le32 "$1"; le32 "$bits"
  le16 259; le16 3; le32 1; le32 1
  le16 262; le16 3; le32 1; le32 $(($1 == 1 ? 1 : 2))
  le16 273; le16 4; le32 1; le32 "$data"
  le16 277; le16 3; le32 1; le32 "$1"
  le16 278; le16 4; le32 1; le32 "$4"
  le16 279; le16 4; le32 1; le32 "$bytes"
  le16 284; le16 3; le32 1; le32 1
  le32 0
  le16 "$2"; le16 "$2"; le16 "$2"; le32 0; le16 0
  i=0
  while [ "$i" -lt "$bytes" ]; do
    byte $(((i * 7 + i / 13 * 29 + (i * i / 97)) & 255))
    i=$((i + 1))
  done
}

# samples <file> <count>: the strip JxrDecApp wrote, whose offset is the
# StripOffsets field (273) of the first directory.
samples() {
  set -- "$1" "$2" $(dec "$1" | cut -d ' ' -f 5-8)
  directory=$(($3 + $4 * 256 + $5 * 65536 + $6 * 16777216))
  entries="$(od -An -v -tu1 -j $((directory + 2)) -N 240 "$1" | tr -s ' \n\r' '   ')"
  offset=""
  set -- "$1" "$2" $entries
  file="$1"; count="$2"; shift 2
  while [ "$#" -ge 12 ]; do
    if [ $(($1 + $2 * 256)) -eq 273 ]; then offset=$(($9 + ${10} * 256 + ${11} * 65536 + ${12} * 16777216)); break; fi
    shift 12
  done
  [ -n "$offset" ] || fail "$file has no StripOffsets field"
  tail -c +$((offset + 1)) "$file" | head -c "$count"
}

# round_trip <label> <samples> <bits> <pixel format number> [encoder options]
round_trip() {
  label="$1"; spp="$2"; bits_per_sample="$3"; format="$4"; shift 4
  rm -f in.tif out.jxr out.tif
  tiff "$spp" "$bits_per_sample" 21 18 > in.tif
  "$ENC" -i in.tif -o out.jxr -c "$format" "$@" > log.txt 2>&1 || fail "$label: JxrEncApp failed: $(cat log.txt)"
  expect "$label: signature" "$(hex_of_n out.jxr 4)" "4949bc01"
  "$DEC" -i out.jxr -o out.tif -c "$format" > log.txt 2>&1 || fail "$label: JxrDecApp failed: $(cat log.txt)"
  count=$((spp * bits_per_sample / 8 * 21 * 18))
  tail -c "$count" in.tif > expected.bin
  samples out.tif "$count" > actual.bin
  same_file "$label: lossless" actual.bin expected.bin
}

msg "lossless round-trips"
round_trip "8-bit gray" 1 8 2
round_trip "16-bit gray" 1 16 3
round_trip "8-bit RGB" 3 8 9
round_trip "8-bit RGB, no overlap, spatial order" 3 8 9 -l 0 -f
round_trip "8-bit RGB, two overlaps, tiles" 3 8 9 -l 2 -U 1 1
round_trip "16-bit RGB" 3 16 10

msg "errors"
if "$DEC" -i missing.jxr -o missing.tif -c 9 > log.txt 2>&1; then fail "JxrDecApp accepts a missing file"; fi
head -c 300 out.jxr > truncated.jxr
if "$DEC" -i truncated.jxr -o truncated.tif -c 10 > log.txt 2>&1; then fail "JxrDecApp accepts a truncated file"; fi
ok "JxrDecApp exits with an error for a missing and a truncated file"

msg "JxrEncApp and JxrDecApp for $TARGET are fine"
