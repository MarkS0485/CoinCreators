#!/usr/bin/env bash
# Massive build queue: generate + compile + regtest-smoke every recipe in recipes/.
# Reuses the proven per-base logic from box-build-all-linux.sh, driven by the variant
# matrix instead of the 4 samples. ccache makes repeat builds of the same base cheap;
# each source/build tree is deleted right after the stripped daemon is collected so the
# disk never fills. Resumable: a variant whose daemon is already in Build/Linux is skipped.
#
# Bitcoin (CMake) and Dash (autotools) build and run natively on the host. PIVX and
# Ravencoin build in an ubuntu:20.04 container against the old toolchain, so their genesis
# smoke test also runs INSIDE the container (old shared libs)  -  same as box-build-all-linux.sh.
#
# Run detached:  nohup bash _scripts/box-build-queue.sh >~/queue.boot 2>&1 &
set -uo pipefail
export HOME=/home/ubuntu
export PATH="$HOME/.dotnet:$HOME/.cargo/bin:$PATH"
CC_ROOT="$HOME/Forge"
CLI="$CC_ROOT/src/Forge.Cli"
REC="$CC_ROOT/recipes"
LOG="$HOME/queue.log"
SUM="$HOME/queue.summary"
NP=8
export CCACHE_DIR="$HOME/.ccache"

mkdir -p "$HOME/Build/Linux" "$HOME/out"
: > "$LOG"
echo "=== build queue $(date -u +%FT%TZ) ===" > "$SUM"

# ---- Slack notifications (best-effort; the build never fails because of Slack) -------------
# Posts a line per build job to Slack so an operator sees the box working in real time. The box
# posts DIRECTLY via the Web API (no portal dependency) using the same bot token the portal uses.
# Set SLACK_TOKEN in the box env to turn it on; unset  every slack_* call is a silent no-op.
# Channels match the portal's defaults; override with SLACK_SERVER_CH / SLACK_FORGE_CH.
SLACK_TOKEN="${SLACK_TOKEN:-}"
SLACK_SERVER_CH="${SLACK_SERVER_CH:-#server-messages}"   # progress + successes
SLACK_FORGE_CH="${SLACK_FORGE_CH:-#forge-errors}"        # build failures
SLACK_HOST="$(hostname 2>/dev/null || echo box)"

# slack_post <channel> <text>  -  fire-and-forget chat.postMessage; retries a couple of times on a
# transient/429, then gives up quietly. python3 builds the JSON so backticks/quotes are escaped safely.
slack_post(){
  [ -n "$SLACK_TOKEN" ] || return 0
  command -v curl >/dev/null 2>&1 && command -v python3 >/dev/null 2>&1 || return 0
  local ch="$1" text="$2" payload i code
  payload=$(python3 -c 'import json,sys;print(json.dumps({"channel":sys.argv[1],"text":sys.argv[2]}))' "$ch" "$text" 2>/dev/null) || return 0
  for i in 1 2 3; do
    code=$(curl -sS -o /tmp/slk_resp -w '%{http_code}' \
      -H "Authorization: Bearer $SLACK_TOKEN" \
      -H "Content-type: application/json; charset=utf-8" \
      -X POST https://slack.com/api/chat.postMessage --data "$payload" 2>/dev/null) || return 0
    grep -q '"ok":true' /tmp/slk_resp 2>/dev/null && return 0
    [ "$code" = 429 ] && { sleep 3; continue; }   # rate-limited  -  back off and retry
    sleep 2
  done
  return 0
}

note(){ echo "$1" | tee -a "$SUM"; echo "$(date -u +%T) $1" >>"$LOG"; }
res(){  printf '%-22s %s\n' "$1" "$2" | tee -a "$SUM"; echo "$(date -u +%T) RESULT $1 $2" >>"$LOG"
  # Mirror the result to Slack, routed by outcome. SKIP (already-built, instant on resume) is left
  # off so re-running the queue doesn't burst hundreds of messages.
  case "$2" in
    SKIP*) ;;
    OK*)   slack_post "$SLACK_SERVER_CH" ":white_check_mark: \`$1\` built OK  -  $2  ($SLACK_HOST)" ;;
    *)     slack_post "$SLACK_FORGE_CH"  ":x: \`$1\` $2  ($SLACK_HOST)" ;;
  esac
}

command -v ccache >/dev/null 2>&1 || sudo apt-get install -y ccache >/dev/null 2>&1 || true
ccache -M 25G >/dev/null 2>&1 || true; ccache -z >/dev/null 2>&1 || true

cd "$CC_ROOT" && git pull -q origin master >>"$LOG" 2>&1 || true
note "building CLI ..."
dotnet build -c Release "$CLI" >>"$LOG" 2>&1 || { note "FATAL: CLI build failed"; exit 1; }
DLL="$CC_ROOT/src/Forge.Cli/bin/Release/net10.0/forge.dll"

TOTAL=$(ls "$REC"/*.json 2>/dev/null | wc -l)
slack_post "$SLACK_SERVER_CH" ":factory: build queue started on \`$SLACK_HOST\`  -  $TOTAL recipe(s) to build. $(date -u +%FT%TZ)"

binname_of(){ python3 -c "import json,sys;print(json.load(open(sys.argv[1]))['branding']['binaryName'])" "$1"; }
base_of(){ python3 -c "import json,sys;print(json.load(open(sys.argv[1]))['base'])" "$1"; }

# Start the daemon on regtest and return 0 once it accepts its genesis (best block height 0).
# Polls debug.log (line-flushed) AND stdout for the marker and exits early  -  the daemon would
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

# ===========================================================================================
# AUTO-ANCHOR (opt-in post-compile checkpointing)  -  Bitcoin base only, for now.
# ===========================================================================================
#
# Why this exists: a brand-new coin has no chain, so it has no real block hashes to pin as
# checkpoints. The engine (forge) therefore CANNOT emit auto-checkpoints itself  -  mining a fake
# chain in C# would diverge from the daemon's real consensus and brick the coin. Instead, the
# recipe carries a DIRECTIVE (checkpointing.autoAnchor) which forge surfaces into the generated
# tree as forge-build.json. This function, running on the real build box with the real compiled
# daemon, mines a throwaway regtest chain, reads back REAL block hashes via RPC, merges them into
# the recipe's checkpointing.static, RE-GENERATES with forge (so forge's own emitter bakes them
# into chainparams.cpp checkpointData  -  identical C++ shape to a hand-specified static checkpoint),
# RECOMPILES, and re-runs the genesis smoke test to confirm the daemon still validates its chain.
#
# ROBUSTNESS CONTRACT: this is best-effort. If ANYTHING fails (no autoAnchor requested, jq/python
# missing, daemon won't start, RPC times out, mining stalls, re-gen fails, recompile fails, or the
# re-smoke-test fails) we log clearly and LEAVE the already-collected non-anchored daemon in place.
# A coin without auto-checkpoints is correct and shippable; a half-anchored or non-compiling coin is
# not. We never overwrite Build/Linux/$BN until the anchored daemon has itself passed the smoke test.
#
# CANNOT BE TESTED FROM THE DEV MACHINE: requires the C++ toolchain + a runnable daemon. Validate on
# a real box (see the report). Tunables below are conservative defaults.
AA_BLOCKS=1000          # blocks to mine before picking checkpoints (the "after 1000 blocks" contract)
AA_MATURITY=100         # coinbase maturity / safety margin; checkpoints picked at most tip-this
AA_MIN_HEIGHT=100       # never checkpoint below this (early blocks are uninteresting / churn)
AA_RPC_WAIT=120         # seconds to wait for the daemon's RPC to come up
AA_MINE_BATCH=200       # generatetoaddress batch size (avoids one giant RPC call)

# Returns 0 and prints nothing useful on success; on failure returns non-zero so the caller falls back.
# Args: $1 = recipe path, $2 = base tree dir, $3 = binary name (e.g. mooncoin)
# On success, leaves a re-generated+recompiled+smoke-tested daemon in $HOME/Build/Linux/$BN.
maybe_autoanchor(){
  local RECIPE="$1" BDIR="$2" BN="$3" D="${BN}d" CLI_BIN
  local OUT="$HOME/out/$BN"               # the freshly-generated tree is still on disk here
  local HINTS="$OUT/forge-build.json"

  # 1. Is auto-anchor even requested? forge-build.json is always written; gate on autoAnchor==true.
  [ -f "$HINTS" ] || { return 1; }
  command -v python3 >/dev/null 2>&1 || { note "  autoanchor: python3 missing, skipping"; return 1; }
  local WANT COUNT NET
  WANT=$(python3  -c "import json;print(json.load(open('$HINTS')).get('autoAnchor',False))" 2>/dev/null) || return 1
  [ "$WANT" = "True" ] || return 1       # not requested -> not an error, just nothing to do
  COUNT=$(python3 -c "import json;print(int(json.load(open('$HINTS')).get('autoAnchorCount',3)))" 2>/dev/null) || return 1
  NET=$(python3   -c "import json;print(json.load(open('$HINTS')).get('networkForMining','regtest'))" 2>/dev/null) || return 1
  [ "$COUNT" -ge 1 ] 2>/dev/null && [ "$COUNT" -le 3 ] 2>/dev/null || COUNT=3
  note "  autoanchor: requested ($COUNT checkpoints on $NET) for $BN"

  # The just-built daemon + cli are in Build/Linux/$BN (collected by the caller).
  local DAEMON="$HOME/Build/Linux/$BN/$D"
  CLI_BIN="$HOME/Build/Linux/$BN/${BN}-cli"
  [ -x "$DAEMON" ] && [ -x "$CLI_BIN" ] || { note "  autoanchor: daemon/cli not found, skipping"; return 1; }

  local DD="/tmp/aa_$BN"; rm -rf "$DD"; mkdir -p "$DD"
  local RPCU=aauser RPCP=aapass
  local CLI=( "$CLI_BIN" "-${NET}" "-datadir=$DD" "-rpcuser=$RPCU" "-rpcpassword=$RPCP" )

  # 2. Start the daemon on the mining network with RPC enabled. -fallbackfee lets the wallet exist;
  #    we only need block generation, not spending. Run in the background; always kill on the way out.
  "$DAEMON" "-${NET}" -datadir="$DD" -rpcuser="$RPCU" -rpcpassword="$RPCP" \
            -server=1 -listen=0 -printtoconsole=0 -daemon=0 >"/tmp/aa_o_$BN" 2>&1 &
  local DP=$!
  # Ensure cleanup no matter how we leave this function.
  local _aa_cleanup="kill $DP 2>/dev/null; wait $DP 2>/dev/null; rm -rf '$DD' /tmp/aa_o_$BN"
  trap "$_aa_cleanup" RETURN

  # 3. Wait for RPC to answer getblockchaininfo.
  local i up=0
  for i in $(seq 1 "$AA_RPC_WAIT"); do
    "${CLI[@]}" getblockchaininfo >/dev/null 2>&1 && { up=1; break; }
    kill -0 "$DP" 2>/dev/null || { note "  autoanchor: daemon died during startup"; return 1; }
    sleep 1
  done
  [ "$up" = 1 ] || { note "  autoanchor: RPC never came up within ${AA_RPC_WAIT}s"; return 1; }

  # 4. A throwaway address to mine to. getnewaddress needs a wallet; create one (ignore if exists).
  "${CLI[@]}" createwallet aa  >/dev/null 2>&1 || "${CLI[@]}" loadwallet aa >/dev/null 2>&1 || true
  local ADDR; ADDR=$("${CLI[@]}" getnewaddress 2>/dev/null) || ADDR=""
  [ -n "$ADDR" ] || { note "  autoanchor: could not derive a mining address"; return 1; }

  # 5. Mine ~AA_BLOCKS + maturity blocks, in batches so no single RPC call is enormous.
  local TARGET=$(( AA_BLOCKS + AA_MATURITY )) made=0
  while [ "$made" -lt "$TARGET" ]; do
    local batch=$AA_MINE_BATCH; [ $(( TARGET - made )) -lt "$batch" ] && batch=$(( TARGET - made ))
    "${CLI[@]}" generatetoaddress "$batch" "$ADDR" >/dev/null 2>&1 || { note "  autoanchor: generatetoaddress failed at height ~$made"; return 1; }
    made=$(( made + batch ))
  done
  local TIP; TIP=$("${CLI[@]}" getblockcount 2>/dev/null) || TIP=0
  [ "$TIP" -ge "$(( AA_MIN_HEIGHT + AA_MATURITY ))" ] 2>/dev/null || { note "  autoanchor: tip $TIP too low after mining"; return 1; }

  # 6. Pick COUNT distinct RANDOM heights in [AA_MIN_HEIGHT, TIP-AA_MATURITY] and read their REAL
  #    hashes via getblockhash. Use python for distinct-random + JSON assembly. We emit a merged
  #    recipe (recipe's existing checkpointing.static + the captured pairs) to /tmp, then re-gen.
  local LO=$AA_MIN_HEIGHT HI=$(( TIP - AA_MATURITY ))
  [ "$HI" -gt "$LO" ] 2>/dev/null || { note "  autoanchor: no valid height window [$LO,$HI]"; return 1; }

  # Capture height->hash pairs into a small JSON array on disk.
  local PAIRS="/tmp/aa_pairs_$BN.json"
  python3 - "$LO" "$HI" "$COUNT" "$PAIRS" <<'PY' || { note "  autoanchor: height selection failed"; return 1; }
import json,random,sys
lo,hi,count,out=int(sys.argv[1]),int(sys.argv[2]),int(sys.argv[3]),sys.argv[4]
span=hi-lo+1
count=min(count,span)
heights=sorted(random.sample(range(lo,hi+1),count))
json.dump(heights,open(out,"w"))
PY
  # Resolve each selected height to its REAL hash via RPC and build the static-checkpoint JSON array.
  # Done in bash (not python) so we reuse the already-quoted ${CLI[@]} array directly.
  local cp_json="[" first=1 h hash
  for h in $(python3 -c "import json;print(' '.join(map(str,json.load(open('$PAIRS')))))"); do
    hash=$("${CLI[@]}" getblockhash "$h" 2>/dev/null) || { note "  autoanchor: getblockhash $h failed"; return 1; }
    # Sanity: confirm getblock accepts it (real, on-chain hash).
    "${CLI[@]}" getblock "$hash" >/dev/null 2>&1 || { note "  autoanchor: getblock $hash failed"; return 1; }
    [ "$first" = 1 ] || cp_json="$cp_json,"
    cp_json="$cp_json{\"height\":$h,\"hash\":\"$hash\"}"
    first=0
  done
  cp_json="$cp_json]"
  rm -f "$PAIRS"

  # 7. Merge the captured checkpoints into the recipe's checkpointing.static and drop the autoAnchor
  #    directive (so the re-gen does NOT recurse), then re-generate with forge. forge's own emitter
  #    bakes them into chainparams.cpp checkpointData using the exact same C++ shape.
  local MERGED="/tmp/aa_recipe_$BN.json"
  AA_CPS="$cp_json" AA_NET="$NET" python3 - "$RECIPE" "$MERGED" <<'PY' || { note "  autoanchor: recipe merge failed"; return 1; }
import json,os,sys
recipe=json.load(open(sys.argv[1]))
caps=json.loads(os.environ["AA_CPS"])
cp=recipe.setdefault("checkpointing",{})
stat=cp.get("static") or []
# Merge by height: captured (real) hashes win over any pre-existing entry at the same height.
by_h={int(c["height"]):c for c in stat}
for c in caps: by_h[int(c["height"])]=c
cp["static"]=[by_h[k] for k in sorted(by_h)]
cp.pop("autoAnchor",None)        # prevent re-gen recursion
cp.pop("autoAnchorCount",None)
json.dump(recipe,open(sys.argv[2],"w"),indent=2)
PY

  # 8. Re-generate into a fresh tree, recompile, and re-run the genesis smoke test. Only on SUCCESS do
  #    we replace the collected daemon. Stop the mining daemon first (frees the datadir + ports).
  eval "$_aa_cleanup"; trap - RETURN     # kill mining daemon now; manual cleanup from here
  local AOUT="$HOME/out/${BN}_anchored"; rm -rf "$AOUT"
  if ! dotnet "$DLL" new --recipe "$MERGED" --base "$BDIR" --out "$AOUT" >>"$LOG" 2>&1; then
    note "  autoanchor: re-generation failed, keeping non-anchored daemon"; rm -rf "$AOUT" "$MERGED"; return 1
  fi
  if cmake -B "$AOUT/build" -S "$AOUT" -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF \
        -DCMAKE_C_COMPILER_LAUNCHER=ccache -DCMAKE_CXX_COMPILER_LAUNCHER=ccache >>"$LOG" 2>&1 \
     && cmake --build "$AOUT/build" -j$NP --target bitcoind >>"$LOG" 2>&1 \
     && [ -x "$AOUT/build/bin/$D" ]; then
    # Smoke-test the ANCHORED daemon into a TEMP dir before clobbering the good one.
    local TMPDST="$HOME/Build/Linux/${BN}__aa"; rm -rf "$TMPDST"; mkdir -p "$TMPDST"
    cp "$AOUT/build/bin/$D" "$TMPDST/" 2>/dev/null; cp "$AOUT/build/bin/${BN}-cli" "$TMPDST/" 2>/dev/null
    strip "$TMPDST"/* 2>/dev/null || true
    if regtest_native "$TMPDST/$D" "${BN}_aa"; then
      collect "$AOUT/build/bin" "$BN" "$D" "${BN}-cli"   # overwrite with the anchored, verified daemon
      rm -rf "$TMPDST" "$AOUT" "$MERGED"
      note "  autoanchor: SUCCESS  -  $COUNT real checkpoints baked into $BN ($NET)"
      return 0
    fi
    note "  autoanchor: anchored daemon FAILED smoke test, keeping non-anchored daemon"; rm -rf "$TMPDST"
  else
    note "  autoanchor: anchored daemon failed to compile, keeping non-anchored daemon"
  fi
  rm -rf "$AOUT" "$MERGED"; return 1
}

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
  slack_post "$SLACK_SERVER_CH" ":hammer_and_wrench: building \`$BN\` ($BASE)  -  [$n/$TOTAL]"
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
      if regtest_native "$HOME/Build/Linux/$BN/$D" "$BN"; then
        genesis=ok
        # Opt-in post-compile auto-anchoring (Bitcoin base only). Best-effort: on any failure it logs
        # and leaves the non-anchored daemon in place, so the coin still ships correctly.
        maybe_autoanchor "$R" "$BDIR" "$BN" || true
      fi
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
slack_post "$SLACK_SERVER_CH" ":checkered_flag: build queue complete on \`$SLACK_HOST\`  -  $ok OK . $genfail genfail . $buildfail buildfail of $n. $(date -u +%FT%TZ)"
echo "## QUEUE_DONE" >>"$LOG"
ccache -s >>"$LOG" 2>&1 || true
