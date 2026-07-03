#!/usr/bin/env bash
# =============================================================================
# package.sh  -  produce PRODUCTION, hardened+stripped artifacts for Forge:
#   1. the `forge` CLI             -  self-contained, ReadyToRun, no PDBs
#   2. the Forge.Agent box agent   -  self-contained, ReadyToRun, no PDBs
#   3. the foundry libraries        -  `dotnet pack` nupkgs (Forge.Core + the four
#      generators) for the eventual NuGet flip that Foundry consumes.
#
# The whole solution builds with TreatWarningsAsErrors + the security/reliability
# analyzers (Directory.Build.props), so a clean package == a clean Release.
#
# Output: ./artifacts/ (tarballs + .sha256 + *.nupkg).
# Usage:  bash package.sh [linux-x64|win-x64]   (default linux-x64; CLI also win-x64)
# =============================================================================
set -euo pipefail

RID="${1:-linux-x64}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT="$HERE/artifacts"
VER="$(grep -oP '(?<=<Version>)[^<]+' "$HERE/Directory.Build.props" | head -1)"
echo "==> Packaging Forge $VER"
rm -rf "$OUT"; mkdir -p "$OUT"

# 0) Clean Release build of everything (fails loud on any analyzer/warning).
dotnet build "$HERE/CoinCreators.slnx" -c Release

publish_selfcontained () { # <projPath> <rid> <name>
  local proj="$1" rid="$2" name="$3" dir="$OUT/$name-$rid"
  dotnet publish "$proj" -c Release -r "$rid" --self-contained true \
    -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false -o "$dir"
  find "$dir" -name '*.pdb' -delete 2>/dev/null || true
  local tar="$OUT/$name-$VER-$rid.tar.gz"
  tar -C "$dir" -czf "$tar" .
  ( cd "$OUT" && sha256sum "$(basename "$tar")" > "$(basename "$tar").sha256" )
  rm -rf "$dir"
  echo "    $tar ($(du -h "$tar" | cut -f1))"
}

# 1) forge CLI (linux + windows so operators can run it either side).
publish_selfcontained "$HERE/src/Forge.Cli/Forge.Cli.csproj" "$RID" "forge-cli"
[ "$RID" = "linux-x64" ] && publish_selfcontained "$HERE/src/Forge.Cli/Forge.Cli.csproj" "win-x64" "forge-cli"

# 2) Forge.Agent box agent (linux only  -  it runs on build nodes).
publish_selfcontained "$HERE/src/Forge.Agent/Forge.Agent.csproj" "linux-x64" "forge-agent"

# 3) Library nupkgs for the NuGet flip (Foundry consumes these).
for p in Forge.Core Forge.Generators.Pow Forge.Generators.Masternode Forge.Generators.Pos Forge.Generators.Token; do
  dotnet pack "$HERE/src/$p/$p.csproj" -c Release -o "$OUT" >/dev/null
done
echo "    nupkgs: $(ls "$OUT"/*.nupkg 2>/dev/null | wc -l) packages"

echo "==> Done. Artifacts in $OUT"
echo "    NOTE: run on a Linux build box (or where nothing locks the DLLs)."
