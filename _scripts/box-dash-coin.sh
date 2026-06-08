set -uo pipefail
export PATH="$HOME/.dotnet:$PATH"
LOG="$HOME/moondash.log"
echo "=== MoonDash (Masternode/X11) end-to-end via foundry $(date -u +%FT%TZ) ===" > "$LOG"

cd "$HOME/CoinCreators"
git pull -q origin master >>"$LOG" 2>&1 || echo "pull warn" >>"$LOG"

# Restore a clean Dash base (the prototype patched it in place).
cp "$HOME/dash-base/src/chainparams.cpp.orig" "$HOME/dash-base/src/chainparams.cpp"

echo ">>> generate MoonDash" | tee -a "$LOG"
rm -rf "$HOME/out/moondash"
if dotnet run -c Release --project src/CoinCreators.Cli -- \
     new --recipe samples/mvp-moondash.json --base "$HOME/dash-base" --out "$HOME/out/moondash" >>"$LOG" 2>&1; then
  echo "generated OK" | tee -a "$LOG"
else
  echo "## GENERATE_FAILED" | tee -a "$LOG"; tail -25 "$LOG"; exit 1
fi

echo ">>> build (autotools, system libs, no gui/wallet)" | tee -a "$LOG"
cd "$HOME/out/moondash"
./autogen.sh >>"$LOG" 2>&1
./configure --without-gui --disable-wallet --disable-tests --disable-bench --disable-fuzz-binary >>"$LOG" 2>&1
if make -j28 >>"$LOG" 2>&1; then
  echo "## BUILD_OK" | tee -a "$LOG"
else
  echo "## BUILD_FAILED ---- errors ----" | tee -a "$LOG"
  grep -iE ': error:|fatal error' "$LOG" | grep -v 'Performing Test' | tail -25 | tee -a "$LOG"; exit 1
fi

DAEMON="$(ls src/*d 2>/dev/null | grep -vE '\-|test' | head -1)"
echo ">>> daemon binary: $DAEMON" | tee -a "$LOG"
file "$DAEMON" | tee -a "$LOG"

echo ">>> mine + accept regtest genesis (X11, via foundry's GenesisH0)" | tee -a "$LOG"
rm -rf /tmp/mdrt; mkdir -p /tmp/mdrt
timeout 90 "$DAEMON" -regtest -datadir=/tmp/mdrt -printtoconsole > /tmp/mdout.txt 2>&1 || true
echo "----- GENESISMINE -----" | tee -a "$LOG"
grep GENESISMINE /tmp/mdout.txt | tee -a "$LOG"
echo "----- accepted? -----" | tee -a "$LOG"
grep -iE 'UpdateTip: new best|init message: Done loading|Assertion|abort' /tmp/mdout.txt | head -4 | tee -a "$LOG"
echo "=== MOONDASH DONE ===" | tee -a "$LOG"
