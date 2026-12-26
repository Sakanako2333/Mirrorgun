#!/bin/sh
# Builds the self-contained Windows x64 exe into dist/. Works on macOS, Linux and Windows (Git Bash).
set -e
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
version=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' Directory.Build.props)
work="${RONMODS_BUILD:-${TMPDIR:-/tmp}/ronmods-build}/publish"
out="dist/Mirrorgun-$version-win-x64"
dotnet publish src/RonMods.App -c Release -r win-x64 --self-contained --artifacts-path "$work" -v q \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none -p:DebugSymbols=false -p:SatelliteResourceLanguages=zh-Hans -o "$work/out"
mkdir -p "$out"
cp "$work/out/Mirrorgun.exe" "$out/"
[ -f docs/使用说明.md ] && cp docs/使用说明.md "$out/使用说明.txt"
[ -f docs/Guide.md ] && cp docs/Guide.md "$out/Guide.txt"
file "$out/Mirrorgun.exe" 2>/dev/null || true
ls -l "$out"
(cd "$out" && shasum -a 256 Mirrorgun.exe | tee Mirrorgun.exe.sha256)
