set -uo pipefail
export HOME=/home/ubuntu
export PATH="$HOME/.dotnet:$PATH"
LOG="$HOME/buildall.log"
SUM="$HOME/buildall.summary"
CLI="$HOME/CoinCreators/src/CoinCreators.Cli"
SAMP="$HOME/CoinCreators/samples"
NP=8
: > "$SUM"
echo "=== build-all Linux (mooncoin-* family) $(date -u +%FT%TZ) ===" > "$LOG"
cd "$HOME/CoinCreators" && git pull -q origin master >>"$LOG" 2>&1 || true
mkdir -p "$HOME/Build/Linux"

note(){ echo "$1" | tee -a "$SUM"; echo "$1" >>"$LOG"; }

clone(){ # dir tag url
  if [ ! -d "$HOME/$1/.git" ]; then git clone --depth 1 --branch "$2" "$3" "$HOME/$1" >>"$LOG" 2>&1; fi
  ( cd "$HOME/$1" && git checkout -- . >/dev/null 2>&1 || true; git clean -xfdq >/dev/null 2>&1 || true )
}

# Run a freshly-built daemon on regtest and record whether it accepts its mined genesis.
regtest_native(){ # daemon label
  local D="$1" L="$2"; rm -rf "/tmp/rt_$L"; mkdir -p "/tmp/rt_$L"
  timeout 150 "$D" -regtest -datadir="/tmp/rt_$L" -printtoconsole > "/tmp/o_$L" 2>&1 || true
  if grep -qE "UpdateTip: new best=.* height=0" "/tmp/o_$L" || grep -qiE "init message: Done [Ll]oading" "/tmp/o_$L"; then
    note "  [$L] genesis ACCEPTED on regtest"
  else
    note "  [$L] genesis FAILED"; grep -iE "error|assert" "/tmp/o_$L" | head -3 | sed 's/^/      /' | tee -a "$SUM" >/dev/null
  fi
}

############ 1/4  mooncoin  (Bitcoin / PoW, CMake, GUI + wallet) ############
note ">>> [1/4] mooncoin  (Bitcoin v29.1, CMake GUI+wallet)"
clone base-bitcoin v29.1 https://github.com/bitcoin/bitcoin.git
rm -rf "$HOME/out/mooncoin"
if dotnet run -c Release --project "$CLI" -- new --recipe "$SAMP/mvp-moon.json" --base "$HOME/base-bitcoin" --out "$HOME/out/mooncoin" >>"$LOG" 2>&1 \
   && cmake -B "$HOME/out/mooncoin/build" -S "$HOME/out/mooncoin" -DBUILD_GUI=ON -DENABLE_WALLET=ON -DBUILD_WALLET_TOOL=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF >>"$LOG" 2>&1 \
   && cmake --build "$HOME/out/mooncoin/build" -j$NP >>"$LOG" 2>&1; then
  DST="$HOME/Build/Linux/mooncoin"; rm -rf "$DST"; mkdir -p "$DST"
  cp "$HOME/out/mooncoin/build/bin/"mooncoin* "$DST/" 2>/dev/null || true
  strip "$DST"/* 2>/dev/null || true
  note "  built: $(ls "$DST" | tr '\n' ' ')"
  regtest_native "$DST/mooncoind" mooncoin
else
  note "  [mooncoin] BUILD FAILED — see buildall.log"
fi

############ 2/4  mooncoin-masternode  (Dash / X11, native autotools) ############
note ">>> [2/4] mooncoin-masternode  (Dash v23.1.3, native autotools, daemon+cli+tx)"
clone base-dash v23.1.3 https://github.com/dashpay/dash.git
rm -rf "$HOME/out/mooncoin-masternode"
if dotnet run -c Release --project "$CLI" -- new --recipe "$SAMP/mvp-moondash.json" --base "$HOME/base-dash" --out "$HOME/out/mooncoin-masternode" >>"$LOG" 2>&1; then
  ( cd "$HOME/out/mooncoin-masternode" && ./autogen.sh >>"$LOG" 2>&1 \
    && ./configure --without-gui --disable-wallet --disable-tests --disable-bench --disable-fuzz-binary >>"$LOG" 2>&1 \
    && make -j$NP >>"$LOG" 2>&1 )
  S="$HOME/out/mooncoin-masternode/src"
  if [ -x "$S/mooncoin-masternoded" ]; then
    DST="$HOME/Build/Linux/mooncoin-masternode"; rm -rf "$DST"; mkdir -p "$DST"
    for b in mooncoin-masternoded mooncoin-masternode-cli mooncoin-masternode-tx; do [ -x "$S/$b" ] && cp "$S/$b" "$DST/"; done
    strip "$DST"/* 2>/dev/null || true
    note "  built: $(ls "$DST" | tr '\n' ' ')"
    regtest_native "$DST/mooncoin-masternoded" mooncoin-masternode
  else
    note "  [mooncoin-masternode] BUILD FAILED — see buildall.log"
  fi
else note "  [mooncoin-masternode] GENERATE FAILED"; fi

############ container helper for old-toolchain coins (PIVX/Raven) ############
# Builds inside ubuntu:20.04, runs the regtest genesis check INSIDE the container
# (old shared libs), prints a RESULT line, leaves binaries in /src/src for collection.
container_build(){ # name daemon extra_apt rust(0/1) extra_configure
  local NAME="$1" DAEMON="$2" XAPT="$3" RUST="$4" XCFG="$5"
  sudo docker run --rm -v "$HOME/out/$NAME:/src" ubuntu:20.04 bash -c '
    set -e; export DEBIAN_FRONTEND=noninteractive
    apt-get update -qq
    apt-get install -y -qq build-essential libtool autotools-dev automake pkg-config bsdmainutils \
      python3 libssl-dev libevent-dev libboost-all-dev libgmp-dev libsodium-dev libdb5.3++-dev \
      curl ca-certificates '"$XAPT"' >/dev/null
    if [ "'"$RUST"'" = "1" ]; then
      curl --proto "=https" --tlsv1.2 -sSf https://sh.rustup.rs | sh -s -- -y --default-toolchain 1.69.0 --profile minimal >/dev/null
      export PATH="$HOME/.cargo/bin:$PATH"
    fi
    cd /src
    ./autogen.sh
    ./configure --without-gui --enable-wallet --with-incompatible-bdb --disable-tests --disable-bench '"$XCFG"'
    make -j'"$NP"'
    echo "## CONTAINER_BUILD_OK"
    for b in '"$DAEMON"' '"${DAEMON%d}"'-cli '"${DAEMON%d}"'-tx; do [ -x "src/$b" ] && strip "src/$b" || true; done
    # PIVX (Zcash-derived) refuses to start without the bundled Sapling params in ~/.pivx-params.
    if [ -d params ] && ls params/*.params >/dev/null 2>&1; then
      mkdir -p "$HOME/.pivx-params"; cp params/*.params "$HOME/.pivx-params/" 2>/dev/null || true
    fi
    rm -rf /tmp/rt && mkdir -p /tmp/rt
    timeout 150 "src/'"$DAEMON"'" -regtest -datadir=/tmp/rt -printtoconsole > /tmp/o 2>&1 || true
    if grep -qE "UpdateTip: new best=.* height=0" /tmp/o || grep -qiE "init message: Done [Ll]oading" /tmp/o; then
      echo "## GENESIS_OK"
    else
      echo "## GENESIS_FAIL"; grep -iE "error|assert" /tmp/o | head -3
    fi
  ' >>"$LOG" 2>&1
}

collect_container(){ # name daemon
  local NAME="$1" DAEMON="$2" STEM="${2%d}"
  local S="$HOME/out/$NAME/src" DST="$HOME/Build/Linux/$NAME"
  rm -rf "$DST"; mkdir -p "$DST"
  for b in "$DAEMON" "$STEM-cli" "$STEM-tx"; do [ -e "$S/$b" ] && sudo cp "$S/$b" "$DST/"; done
  sudo chown -R ubuntu "$DST" 2>/dev/null || true
  note "  built: $(ls "$DST" 2>/dev/null | tr '\n' ' ')"
}

############ 3/4  mooncoin-stake  (PIVX / Quark, container, rust + wallet) ############
note ">>> [3/4] mooncoin-stake  (PIVX v5.6.1, ubuntu:20.04 container, rust+wallet)"
clone base-pivx v5.6.1 https://github.com/PIVX-Project/PIVX.git
rm -rf "$HOME/out/mooncoin-stake"
if dotnet run -c Release --project "$CLI" -- new --recipe "$SAMP/mvp-moonstake.json" --base "$HOME/base-pivx" --out "$HOME/out/mooncoin-stake" >>"$LOG" 2>&1; then
  container_build mooncoin-stake mooncoin-staked "" 1 ""
  if grep -q "## CONTAINER_BUILD_OK" "$LOG" && [ -e "$HOME/out/mooncoin-stake/src/mooncoin-staked" ]; then
    collect_container mooncoin-stake mooncoin-staked
    if tail -40 "$LOG" | grep -q "## GENESIS_OK"; then note "  [mooncoin-stake] genesis ACCEPTED on regtest"; else note "  [mooncoin-stake] genesis check inconclusive (see log)"; fi
  else note "  [mooncoin-stake] BUILD FAILED — see buildall.log"; fi
else note "  [mooncoin-stake] GENERATE FAILED"; fi

############ 4/4  mooncoin-token  (Ravencoin / X16R, container, wallet) ############
note ">>> [4/4] mooncoin-token  (Ravencoin v4.6.1, ubuntu:20.04 container, wallet, X16R genesis)"
clone base-raven v4.6.1 https://github.com/RavenProject/Ravencoin.git
rm -rf "$HOME/out/mooncoin-token"
if dotnet run -c Release --project "$CLI" -- new --recipe "$SAMP/mvp-moontoken.json" --base "$HOME/base-raven" --out "$HOME/out/mooncoin-token" >>"$LOG" 2>&1; then
  container_build mooncoin-token mooncoin-tokend "" 0 "--without-miniupnpc"
  if grep -q "## CONTAINER_BUILD_OK" "$LOG" && [ -e "$HOME/out/mooncoin-token/src/mooncoin-tokend" ]; then
    collect_container mooncoin-token mooncoin-tokend
    if tail -40 "$LOG" | grep -q "## GENESIS_OK"; then note "  [mooncoin-token] genesis ACCEPTED on regtest"; else note "  [mooncoin-token] genesis check inconclusive (see log)"; fi
  else note "  [mooncoin-token] BUILD FAILED — see buildall.log"; fi
else note "  [mooncoin-token] GENERATE FAILED"; fi

note "=== build-all complete $(date -u +%FT%TZ) ==="
echo "## BUILDALL_DONE" >> "$LOG"
