#!/bin/sh
# Packs what is needed to try the program by hand without the real game into one file, Mirrorgun-sandbox.exe: a window to choose a scene, to open
# Mirrorgun on it and to compare afterwards. It makes a folder "sandbox" beside itself and stays in there.
# Usage: tools/try-out.sh, writes dist/try-out-<commit>/Mirrorgun-sandbox.exe
set -e
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
name="try-out-$(git rev-parse --short HEAD)"
[ -z "$(git status --porcelain -- src)" ] || name="$name-changed"
work="${RONMODS_BUILD:-${TMPDIR:-/tmp}/ronmods-build}/try-out"
out="dist/$name"
[ ! -e "$out" ] || { echo "$out is there already." >&2; exit 1; }
scenes="$work/scenes-$$"
trap 'rm -rf "$scenes"' EXIT
dotnet run --project tests/RonMods.EndToEnd.Tests --artifacts-path "$work" -- --try-out "$scenes"
dotnet publish tools/try-out/app -c Release -r win-x64 --self-contained --artifacts-path "$work" -v q \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none -p:DebugSymbols=false -p:SatelliteResourceLanguages=zh-Hans -p:ScenesZip="$scenes/scenes.zip" -o "$work/out-$$"
mkdir -p "$out"
mv "$work/out-$$/Mirrorgun-sandbox.exe" "$out/"
rm -rf "$work/out-$$"
ls -l "$out/Mirrorgun-sandbox.exe"
