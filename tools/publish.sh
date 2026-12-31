#!/bin/sh
# Builds the self-contained Windows x64 exe into dist/. Works on macOS, Linux and Windows (Git Bash).
set -e
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
version=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' Directory.Build.props)
work="${RONMODS_BUILD:-${TMPDIR:-/tmp}/ronmods-build}/publish"
out="dist/Mirrorgun-$version-win-x64"
testing=false exe=Mirrorgun.exe
# NEXUS_TESTING=1 tools/publish.sh: with downloads from Nexus, by the tester's own key. It has a folder of its own, because it must never be released,
# and another name: only Mirrorgun.exe updates itself and offers to move the library.
if [ -n "$NEXUS_TESTING" ]; then testing=true; exe=Mirrorgun-test.exe; work="$work-nexus"; out="dist/test-nexus-$version"; fi
dotnet publish src/RonMods.App -c Release -r win-x64 --self-contained --artifacts-path "$work" -v q \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none -p:DebugSymbols=false -p:SatelliteResourceLanguages=zh-Hans -p:NexusTesting=$testing -o "$work/out"
mkdir -p "$out"
cp "$work/out/Mirrorgun.exe" "$out/$exe"
if command -v python3 >/dev/null 2>&1; then
  # See CETCompat in Directory.Build.props: nobody would notice on a computer that is up to date.
  python3 - "$out/$exe" <<'PY'
import struct, sys
d = open(sys.argv[1], 'rb').read()
pe = struct.unpack_from('<I', d, 0x3c)[0]
count, size = struct.unpack_from('<H', d, pe + 6)[0], struct.unpack_from('<H', d, pe + 20)[0]
sections = [struct.unpack_from('<IIII', d, pe + 24 + size + 40 * i + 8) for i in range(count)]
at, length = struct.unpack_from('<II', d, pe + 24 + 112 + 6 * 8)
start = next(raw + at - va for virtual, va, stored, raw in sections if va <= at < va + max(virtual, stored))
for entry in range(start, start + length, 28):
    kind, _, _, where = struct.unpack_from('<IIII', d, entry + 12)
    if kind == 20 and struct.unpack_from('<I', d, where)[0] & 1: sys.exit('The program is marked as CET compatible. It would not start on a Windows 11 without updates.')
print('Not marked as CET compatible.')
PY
  python3 tools/plain-text.py docs/使用说明.md "$out/使用说明.txt"
  python3 tools/plain-text.py docs/Guide.md "$out/Guide.txt"
fi
file "$out/$exe" 2>/dev/null || true
ls -l "$out"
(cd "$out" && shasum -a 256 $exe | tee $exe.sha256)
