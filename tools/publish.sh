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
  python3 tools/plain-text.py docs/使用说明.md "$out/使用说明.txt"
  python3 tools/plain-text.py docs/Guide.md "$out/Guide.txt"
fi
file "$out/$exe" 2>/dev/null || true
ls -l "$out"
(cd "$out" && shasum -a 256 $exe | tee $exe.sha256)
