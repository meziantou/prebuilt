#!/usr/bin/env bash
#
# Verifies the zpaq binary built by scripts/build-zpaq.sh.
#
#   bash scripts/verify-zpaq.sh <target> [link|run|all]
#
# Targets: linux-x64 | linux-arm64 | win-x64 | osx-arm64
# Modes:
#   link  static-linkage assertions only
#   run   version assertion plus smoke tests (must run on the target platform)
#   all   both (default)
#
# The smoke tests extract an archive written on osx-arm64, whose blocks are
# compressed with LZ77, BWT and context mixing, so that every target decodes the
# same one: the x64 binaries translate its ZPAQL programs to machine code, and
# the arm64 ones interpret them. They also write archives with every method,
# encrypted and with several versions, test and extract them, and check that a
# wrong password and a damaged archive are errors.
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

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
ZPAQ="./zpaq-$TARGET$EXE"
[ -f "$ZPAQ" ] || { echo "missing $ZPAQ" >&2; exit 1; }
chmod +x "$ZPAQ" 2>/dev/null || true

export LC_ALL=C
# Git Bash on Windows rewrites arguments that look like POSIX paths.
export MSYS_NO_PATHCONV=1
export MSYS2_ARG_CONV_EXCL='*'

msg()  { printf '\n\033[1;34m==> %s\033[0m\n' "$*"; }
fail() { printf '\033[1;31mFAIL: %s\033[0m\n' "$*" >&2; exit 1; }
ok()   { printf '  \033[32mok\033[0m %s\n' "$*"; }

# No `echo ... | grep -q` in this script: grep closes the pipe early, the
# writer takes SIGPIPE, and `set -o pipefail` turns that into a spurious failure.
contains() {
  case "$1" in
    *"$2"*) return 0 ;;
    *) return 1 ;;
  esac
}

# shellcheck source=verify-common.sh
. "$SCRIPT_DIR/verify-common.sh"

# ---------------------------------------------------------------------------
# Samples
# ---------------------------------------------------------------------------

# sample.zpaq, written by zpaq 7.15 on osx-arm64 with one version per file:
# lz77.txt (-m2), bwt.txt (-mx4,3ci1) and cm.txt (-m5), 16 lines of text each.
write_sample() {
  base64 -d > sample.zpaq <<'BASE64' || fail "could not decode sample.zpaq"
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
AAAAAAAA/bf8tWEmTphrWru9GDf8URTXhABe/w==
BASE64
}
LZ77_TXT_SHA256="f19e81d374ceb6fe04b22b17d16abffc9245684bbe6c1ee7f20a5390d437bb85"
BWT_TXT_SHA256="58e55222834307327168e92eb5844045556212fe550c99b945d6743152834343"
CM_TXT_SHA256="ac2e9dbf53b20a2748ede6877f8164378cec734b8329066ac100c967fea26e23"

# ---------------------------------------------------------------------------
# Version
# ---------------------------------------------------------------------------

# zpaq has no --version option: with no argument, it prints its banner ("zpaq
# v7.15 journaling archiver, compiled Jan  1 2027") and its usage, and exits
# with 1.
assert_version() {
  output="$("$ZPAQ" 2>&1 < /dev/null | tr -d '\r' || true)"
  banner="$(printf '%s\n' "$output" | awk '/^zpaq v/ && !found { print; found = 1 }')"
  [ -n "$banner" ] || fail "zpaq prints no banner: $output"
  if [ -z "$ZPAQ_VERSION" ]; then
    echo "  ZPAQ_VERSION is not set; skipping the version check ($banner)"
    return 0
  fi
  case "$banner" in
    "zpaq v$ZPAQ_VERSION "*) ok "zpaq reports version $ZPAQ_VERSION ($banner)" ;;
    *) fail "zpaq does not report version $ZPAQ_VERSION: $banner" ;;
  esac
}

# ---------------------------------------------------------------------------
# Smoke tests
# ---------------------------------------------------------------------------

# run <arguments...>: runs zpaq, and shows its output when it fails.
run() {
  "$ZQ" "$@" > zpaq.log 2>&1 < /dev/null || { cat zpaq.log >&2; fail "zpaq $* failed"; }
}

# expect_sha256 <file> <sha256>
expect_sha256() {
  [ -f "$1" ] || fail "$1 was not extracted"
  actual="$(sha256_of "$1")"
  [ "$actual" = "$2" ] || fail "$1 has the SHA-256 $actual, expected $2"
  ok "$1 has the expected content"
}

# expect_exit_code <label> <exit code> <arguments...>
expect_exit_code() {
  label="$1"; expected_code="$2"; shift 2
  code=0
  "$ZQ" "$@" > failure.log 2>&1 < /dev/null || code=$?
  [ "$code" = "$expected_code" ] || { cat failure.log >&2; fail "$label: zpaq $* exited with $code, expected $expected_code"; }
  ok "$label"
}

# same_content <label> <actual file> <expected file>: same_file of
# scripts/verify-common.sh dumps the files, which are too large here.
same_content() {
  [ -f "$2" ] || fail "$1: $2 was not written"
  cmp "$2" "$3" || fail "$1: $2 is not $3"
  ok "$1"
}

smoke_test() {
  workdir="smoke-zpaq-$TARGET"
  rm -rf "$workdir"; mkdir -p "$workdir"
  cd "$workdir"
  ZQ="../$(basename "$ZPAQ")"

  msg "extract the sample"
  write_sample
  run x sample.zpaq -test
  ok "sample.zpaq passes zpaq x -test"
  run x sample.zpaq -to sample
  expect_sha256 sample/lz77.txt "$LZ77_TXT_SHA256"
  expect_sha256 sample/bwt.txt "$BWT_TXT_SHA256"
  expect_sha256 sample/cm.txt "$CM_TXT_SHA256"
  run x sample.zpaq -until 1 -to sample-1
  expect "the files of the first version" "$(ls sample-1)" "lz77.txt"

  msg "add and extract"
  mkdir -p in/dir
  # Text, x86 or arm64 machine code (the binary itself), data that does not
  # compress (an encrypted archive), and an empty file.
  awk 'BEGIN { for (i = 0; i < 10000; i++) printf "line %d: %d %d\n", i, (i * 7919) % 10007, (i * i) % 997 }' > in/text.txt
  cp "$ZQ" in/dir/program.bin
  : > in/empty.txt
  run a random.zpaq in/text.txt -m1 -key secret
  cp random.zpaq in/dir/random.bin
  for method in 0 1 2 3 4 5; do
    run a "m$method.zpaq" in "-m$method" -t2
    run x "m$method.zpaq" -test
    run x "m$method.zpaq" -to "out-$method" -t2
    for file in in/text.txt in/dir/program.bin in/dir/random.bin in/empty.txt; do
      same_content "-m$method: $file" "out-$method/$file" "$file"
    done
  done
  [ "$(file_size m5.zpaq)" -lt "$(file_size m1.zpaq)" ] || fail "m5.zpaq is not smaller than m1.zpaq"
  ok "-m5 compresses more than -m1"

  msg "list"
  run l m1.zpaq
  listing="$(tr -d '\r' < zpaq.log)"
  for file in in/text.txt in/dir/program.bin in/dir/random.bin in/empty.txt; do
    contains "$listing" "$file" || fail "zpaq l does not list $file: $listing"
  done
  ok "the names of m1.zpaq"

  msg "versions"
  printf 'first\n' > versioned.txt
  run a versions.zpaq versioned.txt
  printf 'the second version\n' > versioned.txt
  run a versions.zpaq versioned.txt -force
  run x versions.zpaq versioned.txt -to version-2.txt
  expect "the last version" "$(cat version-2.txt)" "the second version"
  run x versions.zpaq versioned.txt -until 1 -to version-1.txt
  expect "the first version" "$(cat version-1.txt)" "first"

  msg "encryption"
  run x random.zpaq -key secret -to decrypted
  same_content "the encrypted in/text.txt" decrypted/in/text.txt in/text.txt

  msg "errors"
  expect_exit_code "a wrong password is rejected" 2 x random.zpaq -key wrong -test
  expect_exit_code "a missing password is rejected" 2 x random.zpaq -test
  expect_exit_code "a missing archive is an error" 2 x missing.zpaq -test
  # The compressed data of lz77.txt. zpaq extracts the other files.
  cp sample.zpaq damaged.zpaq
  printf '\377\377\377\377' | dd of=damaged.zpaq bs=1 seek=300 conv=notrunc 2>/dev/null
  expect_exit_code "a damaged archive fails zpaq x -test" 1 x damaged.zpaq -test

  cd ..
  ok "all smoke tests passed"
}

# ---------------------------------------------------------------------------

case "$MODE" in
  link|all)
    msg "linkage ($TARGET)"
    assert_linkage "$ZPAQ"
    ;;
esac

case "$MODE" in
  run|all)
    msg "version"
    assert_version
    smoke_test
    ;;
esac

msg "verification passed for $TARGET ($MODE)"
