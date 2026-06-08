set -uo pipefail
export PATH="$HOME/.dotnet:$PATH"
export HOME=/home/ubuntu
LOG="$HOME/moontoken.log"
echo "=== MoonToken (Token/Ravencoin/X16R) end-to-end $(date -u +%FT%TZ) ===" > "$LOG"

git config --global --add safe.directory /home/ubuntu/CoinCreators 2>/dev/null || true
cd "$HOME/CoinCreators"; git pull -q origin master >>"$LOG" 2>&1 || true

# Clean Ravencoin base.
cd "$HOME/raven-base" && git checkout -- . >/dev/null 2>&1 || true && git clean -xfd >/dev/null 2>&1 || true

cd "$HOME/CoinCreators"
rm -rf "$HOME/out/moontoken"
echo ">>> generate MoonToken (host dotnet)" | tee -a "$LOG"
if dotnet run -c Release --project src/CoinCreators.Cli -- \
     new --recipe samples/mvp-moontoken.json --base "$HOME/raven-base" --out "$HOME/out/moontoken" >>"$LOG" 2>&1; then
  echo "generated OK" | tee -a "$LOG"
else
  echo "## GENERATE_FAILED" | tee -a "$LOG"; tail -20 "$LOG"; exit 1
fi

echo ">>> build + run in ubuntu:20.04 container (old toolchain, with wallet)" | tee -a "$LOG"
docker run --rm -v "$HOME/out/moontoken:/src" ubuntu:20.04 bash -c '
  set -e; export DEBIAN_FRONTEND=noninteractive
  apt-get update -qq
  apt-get install -y -qq build-essential libtool autotools-dev automake pkg-config bsdmainutils \
    python3 libssl-dev libevent-dev libboost-all-dev libgmp-dev libsodium-dev libdb5.3++-dev >/dev/null
  cd /src
  ./autogen.sh
  ./configure --without-gui --enable-wallet --with-incompatible-bdb --without-miniupnpc --disable-tests --disable-bench
  make -j28
  echo "## CONTAINER_BUILD_OK"
  DAEMON=$(ls src/*d | grep -vE "\-|test" | head -1); echo "daemon=$DAEMON"; file "$DAEMON"
  rm -rf /tmp/rtrt; mkdir -p /tmp/rtrt
  timeout 120 "$DAEMON" -regtest -datadir=/tmp/rtrt -printtoconsole > /tmp/rtout 2>&1 || true
  echo "----- GENESISMINE -----"; grep GENESISMINE /tmp/rtout | head
  echo "----- accepted? -----"; grep -iE "UpdateTip: new best|init message: Done loading|Errors in block header|Assertion" /tmp/rtout | head -4
' >>"$LOG" 2>&1 && echo "## MOONTOKEN_DONE" >>"$LOG" || { echo "## CONTAINER_FAILED" >>"$LOG"; grep -iE ": error:|fatal error" "$LOG" | grep -v "Performing Test" | tail -20 >>"$LOG"; }
echo "=== end ===" >> "$LOG"
