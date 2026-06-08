set -uo pipefail
export PATH="$HOME/.dotnet:$PATH"
export HOME=/home/ubuntu
LOG="$HOME/moonstake.log"
echo "=== MoonStake (PoS/PIVX/Quark) end-to-end $(date -u +%FT%TZ) ===" > "$LOG"

git config --global --add safe.directory /home/ubuntu/CoinCreators 2>/dev/null || true
cd "$HOME/CoinCreators"; git pull -q origin master >>"$LOG" 2>&1 || true

# Clean PIVX base (restore pristine source).
cd "$HOME/pivx-base" && git checkout -- . >/dev/null 2>&1 || true && git clean -xfd >/dev/null 2>&1 || true

cd "$HOME/CoinCreators"
rm -rf "$HOME/out/moonstake"
echo ">>> generate MoonStake (host dotnet)" | tee -a "$LOG"
if dotnet run -c Release --project src/CoinCreators.Cli -- \
     new --recipe samples/mvp-moonstake.json --base "$HOME/pivx-base" --out "$HOME/out/moonstake" >>"$LOG" 2>&1; then
  echo "generated OK" | tee -a "$LOG"
else
  echo "## GENERATE_FAILED" | tee -a "$LOG"; tail -20 "$LOG"; exit 1
fi

echo ">>> build + run in ubuntu:20.04 container (old toolchain, with wallet)" | tee -a "$LOG"
docker run --rm -v "$HOME/out/moonstake:/src" ubuntu:20.04 bash -c '
  set -e; export DEBIAN_FRONTEND=noninteractive
  apt-get update -qq
  apt-get install -y -qq build-essential libtool autotools-dev automake pkg-config bsdmainutils \
    python3 libssl-dev libevent-dev libboost-all-dev libgmp-dev libsodium-dev libdb5.3++-dev \
    curl ca-certificates >/dev/null
  # PIVX needs Rust (Sapling/librustzcash). ubuntu:20.04 cargo is too old, so use rustup pinned.
  curl -sSf https://sh.rustup.rs | sh -s -- -y --default-toolchain 1.69.0 >/dev/null 2>&1
  export PATH="$HOME/.cargo/bin:/root/.cargo/bin:$PATH"
  cd /src
  ./autogen.sh
  ./configure --without-gui --enable-wallet --with-incompatible-bdb --disable-tests --disable-bench
  make -j8
  echo "## CONTAINER_BUILD_OK"
  DAEMON=$(ls src/*d | grep -vE "\-|test" | head -1); echo "daemon=$DAEMON"; file "$DAEMON"
  rm -rf /tmp/psrt; mkdir -p /tmp/psrt
  timeout 100 "$DAEMON" -regtest -datadir=/tmp/psrt -printtoconsole > /tmp/psout 2>&1 || true
  echo "----- GENESISMINE -----"; grep GENESISMINE /tmp/psout | head
  echo "----- accepted? -----"; grep -iE "UpdateTip: new best|init message: Done loading|Assertion|abort" /tmp/psout | head -4
' >>"$LOG" 2>&1 && echo "## MOONSTAKE_DONE" >>"$LOG" || { echo "## CONTAINER_FAILED" >>"$LOG"; grep -iE ": error:|fatal error" "$LOG" | grep -v "Performing Test" | tail -20 >>"$LOG"; }
echo "=== end ===" >> "$LOG"
