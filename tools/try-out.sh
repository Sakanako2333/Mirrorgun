#!/bin/sh
# Packs what is needed to try the program by hand without the real game: Mirrorgun-sandbox.exe, scenes to try it on, and a menu to start over and
# to check that no file was lost. Everything stays in its own folder. Usage: tools/try-out.sh, writes dist/try-out-<commit>.zip
set -e
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
name="try-out-$(git rev-parse --short HEAD)"
[ -z "$(git status --porcelain -- src)" ] || name="$name-changed"
work="${RONMODS_BUILD:-${TMPDIR:-/tmp}/ronmods-build}/try-out"
out="dist/$name"
[ ! -e "$out" ] || { echo "$out is there already." >&2; exit 1; }
dotnet publish src/RonMods.App -c Release -r win-x64 --self-contained --artifacts-path "$work" -v q \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none -p:DebugSymbols=false -p:SatelliteResourceLanguages=zh-Hans -o "$work/out"
mkdir -p "$out/tools"
cp "$work/out/Mirrorgun.exe" "$out/Mirrorgun-sandbox.exe"
dotnet run --project tests/RonMods.EndToEnd.Tests --artifacts-path "$work" -- --try-out "$out/scenes"
# Windows PowerShell and Notepad read them as UTF-8 only with a mark, and cmd wants its own line ends.
python3 - "$out" <<'P'
import sys
out = sys.argv[1]
for source, target in (('menu.ps1', 'tools/menu.ps1'), ('步骤.txt', '试用步骤.txt')):
    text = open('tools/try-out/' + source, encoding='utf-8').read().replace('\n', '\r\n')
    open(f'{out}/{target}', 'w', encoding='utf-8-sig', newline='').write(text)
open(out + '/沙箱.cmd', 'w', encoding='ascii', newline='').write('@echo off\r\npowershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\\menu.ps1"\r\n')
P
python3 - "$out" <<'P'
import os, sys, zipfile
out = sys.argv[1]
with zipfile.ZipFile(out + '.zip', 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as z:
    for folder, _, files in os.walk(out):
        for f in sorted(files):
            path = os.path.join(folder, f)
            z.write(path, os.path.join(os.path.basename(out), os.path.relpath(path, out)))
P
ls -l "$out.zip"
