set -uo pipefail
LOG="/home/ubuntu/moontoken.log"
echo "=== MoonToken container build (preamble fix) $(date -u +%FT%TZ) ===" > "$LOG"
docker run --rm -v "/home/ubuntu/out/moontoken:/src" ubuntu:20.04 bash -c '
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
  echo "----- accepted? -----"; grep -iE "UpdateTip: new best|init message: Done loading|Errors in block header|Assertion" /tmp/rtout | head -5
' >>"$LOG" 2>&1 && echo "## MOONTOKEN_DONE" >>"$LOG" || echo "## CONTAINER_FAILED" >>"$LOG"
echo "=== end ===" >> "$LOG"
