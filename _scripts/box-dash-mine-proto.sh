set -uo pipefail
cd "$HOME/dash-base"
LOG="$HOME/dash-mine.log"
echo "=== dash compile-and-mine prototype $(date -u +%FT%TZ) ===" > "$LOG"

# Clean slate from a pristine copy.
[ -f src/chainparams.cpp.orig ] || cp src/chainparams.cpp src/chainparams.cpp.orig
cp src/chainparams.cpp.orig src/chainparams.cpp

echo ">>> patch chainparams (new identity + X11 mining loops)" | tee -a "$LOG"
python3 /tmp/dash_patch.py | tee -a "$LOG"

echo ">>> rebuild dashd (ccache-warm)" | tee -a "$LOG"
if make -j28 -C src dashd >>"$LOG" 2>&1; then
  echo "rebuild OK" | tee -a "$LOG"
else
  echo "## REBUILD_FAILED" | tee -a "$LOG"; grep -iE ': error:|error C' "$LOG" | tail -25; exit 1
fi

echo ">>> run dashd -regtest to mine + accept genesis (X11)" | tee -a "$LOG"
rm -rf /tmp/dashrt; mkdir -p /tmp/dashrt
timeout 60 ./src/dashd -regtest -datadir=/tmp/dashrt -printtoconsole > /tmp/dashout.txt 2>&1 || true

echo "----- mined genesis -----" | tee -a "$LOG"
grep GENESISMINE /tmp/dashout.txt | tee -a "$LOG"
echo "----- did the daemon accept it and start? -----" | tee -a "$LOG"
grep -iE 'init message: Done loading|Leaving InitialDownload|height=0|opencon thread|UpdateTip' /tmp/dashout.txt | head -3 | tee -a "$LOG"
echo "----- any assertion/abort? -----" | tee -a "$LOG"
grep -iE 'Assertion|abort|Aborted|Error:' /tmp/dashout.txt | head -5 | tee -a "$LOG"
echo "=== done ===" | tee -a "$LOG"
