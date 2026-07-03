#!/usr/bin/env bash
# =============================================================================
# package.sh  -  produce a PRODUCTION, self-contained, hardened+stripped build of
# the Foundry (CoinGenerators) web app, ready to ship to a server.
#
#   - self-contained linux-x64  (no .NET runtime needed on the box)
#   - ReadyToRun (R2R) AOT precompile -> faster cold start
#   - DebugType=none + DebugSymbols=false -> no PDBs shipped (stripped)
#   - NOT trimmed  -  trimming is unsupported for ASP.NET Core (Razor/MVC/EF use
#     reflection); trimming a web app silently breaks views/model-binding/EF.
#   - single-file is intentionally NOT used  -  the app has a content root with
#     static assets, payment pools and the catalogue that must sit on disk.
#
# Output: ./artifacts/foundry-<version>-linux-x64.tar.gz  (+ a sha256).
# Usage:  bash deploy/package.sh [linux-x64|linux-arm64]
# =============================================================================
set -euo pipefail

RID="${1:-linux-x64}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"   # repo root
PROJ="$HERE/src/Foundry.Core/Foundry.Core.csproj"
OUT="$HERE/artifacts"
PUB="$OUT/publish-$RID"

VER="$(grep -oP '(?<=<Version>)[^<]+' "$PROJ" | head -1)"
echo "==> Packaging Foundry $VER ($RID)"

rm -rf "$PUB"
dotnet publish "$PROJ" \
  -c Release -r "$RID" --self-contained true \
  -p:PublishReadyToRun=true \
  -p:DebugType=none -p:DebugSymbols=false \
  -p:PublishSingleFile=false \
  -o "$PUB"

# Belt-and-braces: drop any stray PDBs the build emitted.
find "$PUB" -name '*.pdb' -delete 2>/dev/null || true
chmod +x "$PUB/Foundry.Core" 2>/dev/null || true

mkdir -p "$OUT"
TARBALL="$OUT/foundry-$VER-$RID.tar.gz"
tar -C "$PUB" -czf "$TARBALL" .
( cd "$OUT" && sha256sum "$(basename "$TARBALL")" > "$(basename "$TARBALL").sha256" )

echo "==> Done: $TARBALL ($(du -h "$TARBALL" | cut -f1))"
echo "    sha256: $(cut -d' ' -f1 "$TARBALL.sha256")"
echo "    Deploy: scp to the box, extract into ~/foundry/app, (re)start the foundry systemd service."
echo "    NOTE: run this on a Linux build box (or where the app isn't running)  -  a running app locks the DLLs."
