set -uo pipefail
export PATH="$HOME/.dotnet:$PATH"
HOST=x86_64-w64-mingw32
OUT="$HOME/out/mooncoin-win"
COLLECT="$HOME/Build/Windows"
LOG="$HOME/winbuild.log"
NP=8
echo "=== Windows cross-build (mooncoin, $HOST) $(date -u +%FT%TZ) ===" > "$LOG"

echo ">>> install mingw-w64 (posix threads)" | tee -a "$LOG"
export DEBIAN_FRONTEND=noninteractive
sudo apt-get update -qq >>"$LOG" 2>&1
sudo apt-get install -y -qq g++-mingw-w64-x86-64 >>"$LOG" 2>&1
# Bitcoin's depends requires the POSIX threading variant of mingw.
sudo update-alternatives --set x86_64-w64-mingw32-g++ /usr/bin/x86_64-w64-mingw32-g++-posix >>"$LOG" 2>&1 || true
sudo update-alternatives --set x86_64-w64-mingw32-gcc /usr/bin/x86_64-w64-mingw32-gcc-posix >>"$LOG" 2>&1 || true

cd "$HOME/CoinCreators" && git pull -q origin master >>"$LOG" 2>&1 || true

echo ">>> generate mooncoin" | tee -a "$LOG"
rm -rf "$OUT"
dotnet run -c Release --project "$HOME/CoinCreators/src/CoinCreators.Cli" -- \
  new --recipe "$HOME/CoinCreators/samples/mvp-moon.json" --base "$HOME/base-bitcoin" --out "$OUT" >>"$LOG" 2>&1

echo ">>> depends WITH Qt ($HOST) — long, first run compiles Qt/boost" | tee -a "$LOG"
if make -C "$HOME/base-bitcoin/depends" HOST=$HOST -j$NP >>"$LOG" 2>&1; then
  echo "## DEPENDS_OK" | tee -a "$LOG"
else
  echo "## DEPENDS_FAIL" | tee -a "$LOG"; tail -25 "$LOG"; exit 1
fi

TOOLCHAIN="$HOME/base-bitcoin/depends/$HOST/toolchain.cmake"
echo ">>> configure (GUI + wallet) toolchain=$TOOLCHAIN" | tee -a "$LOG"
rm -rf "$OUT/build-win"
if cmake -B "$OUT/build-win" -S "$OUT" --toolchain "$TOOLCHAIN" \
     -DBUILD_GUI=ON -DENABLE_WALLET=ON -DBUILD_WALLET_TOOL=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF -DENABLE_HARDENING=ON >>"$LOG" 2>&1 \
   && cmake --build "$OUT/build-win" -j$NP >>"$LOG" 2>&1; then
  echo "## WIN_BUILD_OK" | tee -a "$LOG"
else
  echo "## WIN_BUILD_FAIL" | tee -a "$LOG"; tail -25 "$LOG"; exit 1
fi

echo ">>> collect + strip -> $COLLECT" | tee -a "$LOG"
mkdir -p "$COLLECT/mooncoin"; rm -f "$COLLECT/mooncoin"/*
find "$OUT/build-win/bin" -maxdepth 1 -type f -name '*.exe' -exec cp {} "$COLLECT/mooncoin"/ \;
for f in "$COLLECT/mooncoin"/*.exe; do x86_64-w64-mingw32-strip "$f" 2>/dev/null || true; done
ls -la "$COLLECT/mooncoin" | tee -a "$LOG"
echo "## WINDOWS_DONE" | tee -a "$LOG"
