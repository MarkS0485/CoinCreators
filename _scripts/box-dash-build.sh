set -uo pipefail
export PATH="$HOME/.dotnet:$PATH"
LOG="$HOME/dash-build.log"
echo "=== dash build $(date -u +%FT%TZ) ===" > "$LOG"

echo ">>> deps" | tee -a "$LOG"
export DEBIAN_FRONTEND=noninteractive
sudo apt-get install -y -qq \
  build-essential libtool autotools-dev automake pkg-config bsdmainutils python3 \
  libssl-dev libevent-dev libboost-all-dev libgmp-dev >>"$LOG" 2>&1 || echo "apt warn" | tee -a "$LOG"

echo ">>> clone dash v23.1.3" | tee -a "$LOG"
if [ ! -d "$HOME/dash-base/.git" ]; then
  git clone --depth 1 --branch v23.1.3 https://github.com/dashpay/dash.git "$HOME/dash-base" >>"$LOG" 2>&1
fi
cd "$HOME/dash-base"

echo ">>> autogen + configure (no gui/wallet)" | tee -a "$LOG"
./autogen.sh >>"$LOG" 2>&1
./configure --without-gui --disable-wallet --disable-tests --disable-bench --disable-fuzz-binary >>"$LOG" 2>&1

echo ">>> make -j28" | tee -a "$LOG"
if make -j28 >>"$LOG" 2>&1; then
  echo "## DASH BUILD_OK" | tee -a "$LOG"
  ls -la src/dashd | tee -a "$LOG"
  file src/dashd | tee -a "$LOG"
else
  echo "## DASH BUILD_FAILED ---- errors ----" | tee -a "$LOG"
  grep -iE 'error:|fatal error|undefined reference' "$LOG" | grep -v 'Performing Test' | tail -30
fi
echo "=== done ===" | tee -a "$LOG"
