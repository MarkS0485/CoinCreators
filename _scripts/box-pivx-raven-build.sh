set -uo pipefail
LOG="$HOME/pivx-raven-build.log"
echo "=== pivx + raven vanilla build $(date -u +%FT%TZ) ===" > "$LOG"
export DEBIAN_FRONTEND=noninteractive
sudo apt-get install -y -qq build-essential libtool autoconf automake pkg-config bsdmainutils \
  python3 libssl-dev libevent-dev libboost-all-dev libgmp-dev libsodium-dev >>"$LOG" 2>&1 || echo "apt warn" >>"$LOG"

build_one() {
  local name="$1" repo="$2" tag="$3" bin="$4"; shift 4
  echo "" | tee -a "$LOG"; echo "############ $name $tag ############" | tee -a "$LOG"
  [ -d "$HOME/$name/.git" ] || git clone --depth 1 --branch "$tag" "$repo" "$HOME/$name" >>"$LOG" 2>&1
  cd "$HOME/$name"
  ./autogen.sh >>"$LOG" 2>&1 || { echo "## $name AUTOGEN_FAILED" | tee -a "$LOG"; return; }
  if ./configure --without-gui --disable-wallet --disable-tests --disable-bench "$@" >>"$LOG" 2>&1; then
    if make -j28 >>"$LOG" 2>&1; then
      echo "## $name BUILD_OK" | tee -a "$LOG"; file "src/$bin" 2>/dev/null | tee -a "$LOG"
    else
      echo "## $name MAKE_FAILED ---- errors ----" | tee -a "$LOG"
      grep -iE ': error:|error C|fatal error' "$LOG" | grep -v 'Performing Test' | tail -25 | tee -a "$LOG"
    fi
  else
    echo "## $name CONFIGURE_FAILED ---- config.log tail ----" | tee -a "$LOG"
    tail -20 "$HOME/$name/config.log" 2>/dev/null | tee -a "$LOG"
  fi
}

build_one pivx-base  https://github.com/PIVX-Project/PIVX.git        v5.6.1 pivxd
build_one raven-base https://github.com/RavenProject/Ravencoin.git  v4.6.1 ravend --without-miniupnpc
echo "=== done ===" | tee -a "$LOG"
