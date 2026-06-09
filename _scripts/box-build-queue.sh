#!/usr/bin/env bash
# Massive build queue: generate + compile + regtest-smoke every recipe in recipes/.
# Reuses the proven per-base logic from box-build-all-linux.sh, driven by the variant
# matrix instead of the 4 samples. ccache makes repeat builds of the same base cheap;
# each source/build tree is deleted right after the stripped daemon is collected so the
# disk never fills. Resumable: a variant whose daemon is already in Build/Linux is skipped.
#
# Bitcoin (CMake) and Dash (autotools) build and run natively on the host. PIVX and
# Ravencoin build in an ubuntu:20.04 container against the old toolchain, so their genesis
# smoke test also runs INSIDE the container (old shared libs) — same as box-build-all-linux.sh.
#
# Run detached:  nohup bash _scripts/box-build-queue.sh >~/queue.boot 2>&1 &
set -uo pipefail
export HOME=/home/ubuntu
export PATH="$HOME/.dotnet:$HOME/.cargo/bin:$PATH"
CC_ROOT="$HOME/CoinCreators"
CLI="$CC_ROOT/src/CoinCreators.Cli"
REC="$CC_ROOT/recipes"
LOG="$HOME/queue.log"
SUM="$HOME/queue.summary"
NP=8
export CCACHE_DIR="$HOME/.ccache"

mkdir -p "$HOME/Build/Linux" "$HOME/out"
: > "$LOG"
echo "=== build queue $(date -u +%FT%TZ) ===" > "$SUM"

note(){ echo "$1" | tee -a "$SUM"; echo "$(date -u +%T) $1" >>"$LOG"; }
res(){  printf '%-22s %s\n' "$1" "$2" | tee -a "$SUM"; echo "$(date -u +%T) RESULT $1 $2" >>"$LOG"; }

command -v ccache >/dev/null 2>&1 || sudo apt-get install -y ccache >/dev/null 2>&1 || true
ccache -M 25G >/dev/null 2>&1 || true; ccache -z >/dev/null 2>&1 || true

cd "$CC_ROOT" && git pull -q origin master >>"$LOG" 2>&1 || true
note "building CLI ..."
dotnet build -c Release "$CLI" >>"$LOG" 2>&1 || { note "FATAL: CLI build failed"; exit 1; }
DLL="$CC_ROOT/src/CoinCreators.Cli/bin/Release/net10.0/coincreators.dll"

binname_of(){ python3 -c "import json,sys;print(json.load(open(sys.argv[1]))['branding']['binaryName'])" "$1"; }
base_of(){ python3 -c "import json,sys;print(json.load(open(sys.argv[1]))['base'])" "$1"; }

# Start the daemon on regtest and return 0 once it accepts its genesis (best block height 0).
# Polls debug.log (line-flushed) AND stdout for the marker and exits early — the daemon would
# otherwise idle for the full window since it never exits on its own. Up to 300s for slow
# startup genesis mining. The post-kill grep is the authoritative check (stdout flushes on exit).
regtest_native(){ local D="$1" L="$2"; local DD="/tmp/rt_$L"; rm -rf "$DD"; mkdir -p "$DD"
  "$D" -regtest -datadir="$DD" -printtoconsole >"/tmp/o_$L" 2>&1 &
  local dp=$! dl="$DD/regtest/debug.log" i
  for i in $(seq 1 300); do
    grep -qE "UpdateTip: new best=.* height=0|init message: Done [Ll]oading" "/tmp/o_$L" "$dl" 2>/dev/null && break
    kill -0 "$dp" 2>/dev/null || break
    sleep 1
  done
  kill "$dp" 2>/dev/null; wait "$dp" 2>/dev/null
  grep -qE "UpdateTip: new best=.* height=0|init message: Done [Ll]oading" "/tmp/o_$L" "$dl" 2>/dev/null; }

collect(){ local SRC="$1" BN="$2"; shift 2; local DST="$HOME/Build/Linux/$BN"; rm -rf "$DST"; mkdir -p "$DST"
  for b in "$@"; do [ -e "$SRC/$b" ] && { sudo cp "$SRC/$b" "$DST/" 2>/dev/null || cp "$SRC/$b" "$DST/"; }; done
  sudo chown -R ubuntu "$DST" 2>/dev/null || true; strip "$DST"/* 2>/dev/null || true; }

# container build + in-container regtest for old-toolchain bases (PIVX/Raven). Writes a
# per-variant clog so result detection never picks up a previous variant's marker.
container_build(){ # name daemon rust(0/1) extra_configure  -> writes $HOME/out/$1.clog
  local NAME="$1" DAEMON="$2" RUST="$3" XCFG="$4" CLOG="$HOME/out/$1.clog"
  sudo docker run --rm -v "$HOME/out/$NAME:/src" -v "$HOME/.ccache:/root/.ccache" ubuntu:20.04 bash -c '
    set -e; export DEBIAN_FRONTEND=noninteractive; export CCACHE_DIR=/root/.ccache
    apt-get update -qq
    apt-get install -y -qq build-essential libtool autotools-dev automake pkg-config bsdmainutils \
      python3 libssl-dev libevent-dev libboost-all-dev libgmp-dev libsodium-dev libdb5.3++-dev \
      ccache curl ca-certificates >/dev/null
    ccache -M 25G >/dev/null 2>&1 || true
    # Use ccache via its compiler symlinks (/usr/lib/ccache/{gcc,g++}) rather than CC="ccache gcc",
    # which recurses ("the name of the ccache binary must be ccache") inside the container build.
    export PATH="/usr/lib/ccache:$PATH"
    if [ "'"$RUST"'" = "1" ]; then
      curl --proto "=https" --tlsv1.2 -sSf https://sh.rustup.rs | sh -s -- -y --default-toolchain 1.69.0 --profile minimal >/dev/null
      export PATH="$HOME/.cargo/bin:$PATH"
    fi
    cd /src
    ./autogen.sh >/dev/null
    ./configure --without-gui --enable-wallet --with-incompatible-bdb \
      --disable-tests --disable-bench '"$XCFG"' >/dev/null
    make -j'"$NP"'
    echo "## CONTAINER_BUILD_OK"
    for b in '"$DAEMON"' '"${DAEMON%d}"'-cli '"${DAEMON%d}"'-tx; do [ -x "src/$b" ] && strip "src/$b" || true; done
    if [ -d params ] && ls params/*.params >/dev/null 2>&1; then mkdir -p /root/.pivx-params; cp params/*.params /root/.pivx-params/ 2>/dev/null || true; fi
    rm -rf /tmp/rt && mkdir -p /tmp/rt
    "src/'"$DAEMON"'" -regtest -datadir=/tmp/rt -printtoconsole >/tmp/o 2>&1 &
    DP=$!
    for i in $(seq 1 300); do
      grep -qE "UpdateTip: new best=.* height=0|init message: Done [Ll]oading" /tmp/o /tmp/rt/regtest/debug.log 2>/dev/null && break
      kill -0 $DP 2>/dev/null || break
      sleep 1
    done
    kill $DP 2>/dev/null; wait $DP 2>/dev/null
    if grep -qE "UpdateTip: new best=.* height=0|init message: Done [Ll]oading" /tmp/o /tmp/rt/regtest/debug.log 2>/dev/null; then echo "## GENESIS_OK"; else echo "## GENESIS_FAIL"; grep -iE "error|assert" /tmp/o | head -3; fi
  ' >"$CLOG" 2>&1
  cat "$CLOG" >>"$LOG"
}

n=0; ok=0; genfail=0; buildfail=0
for R in "$REC"/*.json; do
  [ -e "$R" ] || continue
  n=$((n+1))
  BN=$(binname_of "$R"); BASE=$(base_of "$R"); D="${BN}d"
  if [ -x "$HOME/Build/Linux/$BN/$D" ]; then res "$BN" "SKIP (already built)"; ok=$((ok+1)); continue; fi
  note ">>> [$n] $BN  ($BASE)  recipe=$(basename "$R")"
  rm -rf "$HOME/out/$BN"
  case "$BASE" in
    Bitcoin)   BDIR="$HOME/base-bitcoin" ;;
    Dash)      BDIR="$HOME/base-dash" ;;
    Pivx)      BDIR="$HOME/base-pivx" ;;
    Ravencoin) BDIR="$HOME/base-raven" ;;
    *) res "$BN" "GENFAIL (unknown base $BASE)"; genfail=$((genfail+1)); continue ;;
  esac
  if ! dotnet "$DLL" new --recipe "$R" --base "$BDIR" --out "$HOME/out/$BN" >>"$LOG" 2>&1; then
    res "$BN" "GENFAIL"; genfail=$((genfail+1)); rm -rf "$HOME/out/$BN"; continue
  fi

  built=0; genesis=""
  if [ "$BASE" = "Bitcoin" ]; then
    O="$HOME/out/$BN"
    if cmake -B "$O/build" -S "$O" -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF \
         -DCMAKE_C_COMPILER_LAUNCHER=ccache -DCMAKE_CXX_COMPILER_LAUNCHER=ccache >>"$LOG" 2>&1 \
       && cmake --build "$O/build" -j$NP --target bitcoind >>"$LOG" 2>&1 \
       && [ -x "$O/build/bin/$D" ]; then
      collect "$O/build/bin" "$BN" "$D" "${BN}-cli"; built=1
      regtest_native "$HOME/Build/Linux/$BN/$D" "$BN" && genesis=ok
    fi
  elif [ "$BASE" = "Dash" ]; then
    ( cd "$HOME/out/$BN" && ./autogen.sh >>"$LOG" 2>&1 \
      && ./configure CC="ccache gcc" CXX="ccache g++" --without-gui --disable-wallet --disable-tests \
           --disable-bench --disable-fuzz-binary >>"$LOG" 2>&1 \
      && make -j$NP >>"$LOG" 2>&1 ) || true
    if [ -x "$HOME/out/$BN/src/$D" ]; then
      collect "$HOME/out/$BN/src" "$BN" "$D" "${BN}-cli" "${BN}-tx"; built=1
      regtest_native "$HOME/Build/Linux/$BN/$D" "$BN" && genesis=ok
    fi
  else
    RUST=0; XCFG=""
    [ "$BASE" = "Pivx" ] && RUST=1
    [ "$BASE" = "Ravencoin" ] && XCFG="--without-miniupnpc"
    container_build "$BN" "$D" "$RUST" "$XCFG"
    CLOG="$HOME/out/$BN.clog"
    if grep -q "## CONTAINER_BUILD_OK" "$CLOG" && [ -e "$HOME/out/$BN/src/$D" ]; then
      collect "$HOME/out/$BN/src" "$BN" "$D" "${BN}-cli" "${BN}-tx"; built=1
      grep -q "## GENESIS_OK" "$CLOG" && genesis=ok
    fi
    rm -f "$CLOG"
  fi

  if [ "$built" != 1 ]; then res "$BN" "BUILDFAIL"; buildfail=$((buildfail+1)); rm -rf "$HOME/out/$BN"; continue; fi
  if [ "$genesis" = ok ]; then res "$BN" "OK (genesis accepted)"; ok=$((ok+1));
  else res "$BN" "BUILT but genesis FAILED"; buildfail=$((buildfail+1)); fi
  rm -rf "$HOME/out/$BN"   # reclaim disk; keep only the stripped binaries
done

note "=== queue complete: $ok OK, $genfail genfail, $buildfail buildfail of $n ($(date -u +%FT%TZ)) ==="
echo "## QUEUE_DONE" >>"$LOG"
ccache -s >>"$LOG" 2>&1 || true
