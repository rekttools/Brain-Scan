#!/usr/bin/env sh
# Builds self-contained single-file binaries for Windows and Linux and writes SHA256SUMS.txt.
# Usage (from the repo root):  sh installer/publish.sh [version]
set -eu
VERSION="${1:-0.2.11}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export NUGET_PACKAGES="$ROOT/source/packages-cache" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
OUT="$ROOT/releases/$VERSION"
mkdir -p "$OUT"
SUMS=""
for RID in win-x64 linux-x64; do
  dotnet publish "$ROOT/source/BrainScan.Cli/BrainScan.Cli.csproj" -c Release -r "$RID" \
    --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true -p:DebugType=none \
    -p:Version="$VERSION" -o "$OUT/$RID"
  case "$RID" in win-*) EXE=brainscan.exe ;; *) EXE=brainscan ;; esac
  SUMS="$SUMS$(cd "$OUT" && sha256sum "$RID/$EXE")
"
done
# Terminal profile package: scripts, fragment, VT323 font + OFL, and the one icon file.
mkdir -p "$OUT/terminal-profile/icon"
cp -R "$ROOT/terminal-profile/." "$OUT/terminal-profile/"
cp "$ROOT/assets/icon/Brain-Scan.ico" "$OUT/terminal-profile/icon/Brain-Scan.ico"
mkdir -p "$OUT/context-menu"
cp "$ROOT/installer/install-context-menu.ps1" "$ROOT/installer/uninstall-context-menu.ps1" "$OUT/context-menu/"
cp "$ROOT/LICENSE" "$ROOT/THIRD-PARTY-NOTICES.md" "$OUT/"
for F in $(cd "$OUT" && find terminal-profile -type f | sort) LICENSE THIRD-PARTY-NOTICES.md; do
  SUMS="$SUMS$(cd "$OUT" && sha256sum "$F")
"
done
printf "%s" "$SUMS" > "$OUT/SHA256SUMS.txt"
cat "$OUT/SHA256SUMS.txt"
