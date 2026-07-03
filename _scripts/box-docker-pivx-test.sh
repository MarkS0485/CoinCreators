set -uo pipefail
LOG="$HOME/docker-pivx.log"
echo "=== docker ubuntu:20.04 PIVX compile test $(date -u +%FT%TZ) ===" > "$LOG"

export DEBIAN_FRONTEND=noninteractive
if ! command -v docker >/dev/null 2>&1; then
  sudo apt-get install -y -qq docker.io >>"$LOG" 2>&1
fi
sudo systemctl start docker >>"$LOG" 2>&1 || true
sudo docker pull ubuntu:20.04 >>"$LOG" 2>&1

# Build PIVX inside an old-toolchain container (gcc-9, boost 1.71, openssl 1.1  -  what the base expects).
sudo docker run --rm -v "$HOME/pivx-base:/src" ubuntu:20.04 bash -c '
  set -e
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -qq
  apt-get install -y -qq build-essential libtool autotools-dev automake pkg-config bsdmainutils \
    python3 libssl-dev libevent-dev libboost-all-dev libgmp-dev libsodium-dev libdb5.3++-dev git >/dev/null
  cd /src
  git clean -xfd >/dev/null 2>&1 || true
  ./autogen.sh
  ./configure --without-gui --disable-wallet --disable-tests --disable-bench --with-incompatible-bdb
  make -j28
  echo "PIVX_DOCKER_BUILD_OK"
  file src/pivxd
' >>"$LOG" 2>&1 && echo "## DOCKER_PIVX_OK" >>"$LOG" || { echo "## DOCKER_PIVX_FAILED" >>"$LOG"; grep -iE ": error:|fatal error" "$LOG" | grep -v "Performing Test" | tail -15 >>"$LOG"; }
echo "=== done ===" >> "$LOG"
