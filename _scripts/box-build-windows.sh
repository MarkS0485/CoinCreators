set -euo pipefail
export PATH="$HOME/.dotnet:$PATH"
HOST=x86_64-w64-mingw32
OUT="$HOME/out/moon"
COLLECT="$HOME/Build/Windows"

# Regenerate from current source (so it matches the latest branding/genesis).
echo "===STAGE generate==="
rm -rf "$OUT"
dotnet run -c Release --project "$HOME/CoinCreators/src/CoinCreators.Cli" -- \
  new --recipe "$HOME/CoinCreators/samples/mvp-moon.json" --base "$HOME/base-bitcoin" --out "$OUT"

# Build the Windows dependencies INCLUDING Qt (no NO_QT this time). Long; cached after first run.
echo "===STAGE depends WITH Qt ($HOST) — long==="
make -C "$HOME/base-bitcoin/depends" HOST=$HOST -j28

TOOLCHAIN="$HOME/base-bitcoin/depends/$HOST/toolchain.cmake"
echo "toolchain: $TOOLCHAIN"

echo "===STAGE configure (GUI + wallet)==="
rm -rf "$OUT/build-win"
cmake -B "$OUT/build-win" -S "$OUT" --toolchain "$TOOLCHAIN" \
  -DBUILD_GUI=ON -DENABLE_WALLET=ON -DBUILD_WALLET_TOOL=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF -DENABLE_HARDENING=ON

echo "===STAGE build (all enabled targets)==="
cmake --build "$OUT/build-win" -j28

echo "===COLLECT -> $COLLECT==="
mkdir -p "$COLLECT"; rm -f "$COLLECT"/*
find "$OUT/build-win/bin" -maxdepth 1 -type f -name '*.exe' -exec cp {} "$COLLECT"/ \;
# Strip debug symbols (PE via the mingw strip) for release-sized artifacts.
for f in "$COLLECT"/*.exe; do x86_64-w64-mingw32-strip "$f" 2>/dev/null || true; done
ls -la "$COLLECT"
file "$COLLECT"/*.exe | sed 's/,.*//'
echo "===WINDOWS GUI BUILD DONE==="
