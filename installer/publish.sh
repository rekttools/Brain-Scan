#!/usr/bin/env sh
# Builds self-contained Brain Scan packages and SHA256SUMS.txt.
# On Windows, also builds the WiX MSI. On other systems the MSI step is skipped.
# Usage (from the repo root):  sh installer/publish.sh [version]
set -eu
VERSION="${1:-1.0.2}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export NUGET_PACKAGES="$ROOT/source/packages-cache" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
OUT="$ROOT/releases/$VERSION"
mkdir -p "$OUT/terminal-profile/icon" "$OUT/context-menu" "$ROOT/dev-logs/pack-work" "$ROOT/dev-logs/msi-work/payload/context-menu" "$ROOT/dev-logs/msi-work/payload/terminal-profile/icon"
SHA="$(git -C "$ROOT" rev-parse HEAD)"
INFO="$VERSION+$SHA"
CSPROJ="$ROOT/source/BrainScan.Cli/BrainScan.Cli.csproj"
for RID in win-x64 linux-x64; do
  dotnet publish "$CSPROJ" -c Release -r "$RID" --self-contained true \
    -p:PublishSingleFile=true -p:PublishTrimmed=true \
    -p:DebugType=none -p:DebugSymbols=false -p:CopyOutputSymbolsToPublishDirectory=false \
    -p:Version="$VERSION" -p:SourceRevisionId="$SHA" -p:InformationalVersion="$INFO" \
    -p:IncludeSourceRevisionInInformationalVersion=false \
    -o "$OUT/$RID"
done
cp "$ROOT/README.md" "$ROOT/LICENSE" "$ROOT/THIRD-PARTY-NOTICES.md" "$OUT/"
cp -R "$ROOT/terminal-profile/." "$OUT/terminal-profile/"
cp "$ROOT/assets/icon/Brain-Scan.ico" "$OUT/terminal-profile/icon/Brain-Scan.ico"
cp "$ROOT/assets/icon/Brain-Scan.ico" "$OUT/win-x64/Brain-Scan.ico"
cp "$ROOT/installer/install-context-menu.ps1" "$ROOT/installer/uninstall-context-menu.ps1" "$OUT/context-menu/"
cp "$OUT/win-x64/brainscan.exe" "$OUT/win-x64/Brain-Scan.ico" "$ROOT/README.md" "$ROOT/LICENSE" "$ROOT/THIRD-PARTY-NOTICES.md" "$ROOT/dev-logs/msi-work/payload/"
cp -R "$OUT/context-menu/." "$ROOT/dev-logs/msi-work/payload/context-menu/"
cp -R "$OUT/terminal-profile/." "$ROOT/dev-logs/msi-work/payload/terminal-profile/"

find_wix() {
  if command -v wix >/dev/null 2>&1; then
    command -v wix
    return 0
  fi
  prof="${USERPROFILE:-${HOME:-}}"
  if [ -n "$prof" ] && [ -f "$prof/.dotnet/tools/wix.exe" ]; then
    printf '%s\n' "$prof/.dotnet/tools/wix.exe"
    return 0
  fi
  if [ -n "$prof" ] && [ -f "$prof/.dotnet/tools/wix" ]; then
    printf '%s\n' "$prof/.dotnet/tools/wix"
    return 0
  fi
  return 1
}

if [ -n "${WINDIR:-}" ]; then
  if WIX_FOUND="$(find_wix)"; then
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$ROOT/installer/build-msi.ps1" \
      -Version "$VERSION" -PayloadDir "$ROOT/dev-logs/msi-work/payload" \
      -OutMsi "$OUT/BrainScan-$VERSION-win-x64.msi" -SourceExe "$OUT/win-x64/brainscan.exe" \
      -WixPath "$WIX_FOUND"
  else
    echo "MSI skipped: WiX was not found on PATH or in the current user's dotnet tools."
  fi
else
  echo "MSI skipped: WiX build runs on Windows."
fi

python3 - "$ROOT" "$OUT" "$VERSION" <<'PY'
import hashlib, json, os, sys
root, out, version = sys.argv[1:]
def files(kind):
    rows = []
    def add(rel, src):
        rows.append({"rel": rel.replace("\\", "/"), "src": src})
    if kind == "zip":
        add("brainscan.exe", os.path.join(out, "win-x64", "brainscan.exe"))
        add("Brain-Scan.ico", os.path.join(out, "win-x64", "Brain-Scan.ico"))
        for rel in ("README.md", "LICENSE", "THIRD-PARTY-NOTICES.md"):
            add(rel, os.path.join(out, rel))
        for folder in ("context-menu", "terminal-profile"):
            base = os.path.join(out, folder)
            for dirpath, _, names in os.walk(base):
                for name in sorted(names):
                    src = os.path.join(dirpath, name)
                    rel = folder + "/" + os.path.relpath(src, base).replace("\\", "/")
                    add(rel, src)
    else:
        add("brainscan", os.path.join(out, "linux-x64", "brainscan"))
        for rel in ("README.md", "LICENSE", "THIRD-PARTY-NOTICES.md"):
            add(rel, os.path.join(out, rel))
    return rows
work = os.path.join(root, "dev-logs", "pack-work")
os.makedirs(work, exist_ok=True)
specs = [
    ("zip", os.path.join(out, f"BrainScan-{version}-win-x64.zip"), f"BrainScan-{version}-win-x64", "brainscan.exe"),
    ("tar", os.path.join(out, f"BrainScan-{version}-linux-x64.tar.gz"), f"BrainScan-{version}-linux-x64", "brainscan"),
]
for kind, dest, prefix, exe in specs:
    path = os.path.join(work, kind + ".json")
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        json.dump({"kind": kind, "out": dest, "prefix": prefix, "exec": exe, "files": files(kind)}, f)
    rc = os.system(f'dotnet run --project "{os.path.join(root, "installer", "pack", "PackArchives.csproj")}" -c Release -- pack "{path}"')
    if rc != 0:
        sys.exit(rc)
zip_path, tar_path = specs[0][1], specs[1][1]
rc = os.system(f'dotnet run --project "{os.path.join(root, "installer", "pack", "PackArchives.csproj")}" -c Release --no-build -- verify "{zip_path}" "{tar_path}"')
if rc != 0:
    sys.exit(rc)
lines = []
for dirpath, _, names in os.walk(out):
    for name in names:
        if name == "SHA256SUMS.txt":
            continue
        src = os.path.join(dirpath, name)
        rel = os.path.relpath(src, out).replace("\\", "/")
        digest = hashlib.sha256(open(src, "rb").read()).hexdigest()
        lines.append(f"{digest}  {rel}")
lines.sort(key=lambda s: s.split("  ", 1)[1])
with open(os.path.join(out, "SHA256SUMS.txt"), "w", encoding="ascii", newline="\n") as f:
    f.write("\n".join(lines) + "\n")
print("\n".join(lines))
PY
