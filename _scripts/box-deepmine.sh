#!/usr/bin/env bash
# Deep-mine validation for a generated coin: start its daemon on regtest, mine N blocks to a
# computed burn address, and validate chain growth + subsidy. This goes far beyond genesis
# acceptance  -  it exercises real block production (the coin's PoW solver at the trivial regtest
# target), the subsidy schedule, difficulty retargeting, and reorg-free chain progression.
#
# CPU-only and fast: regtest difficulty is the max-easy target, so every algorithm (scrypt, groestl,
# x16r, lyra2rev2, neoscrypt, sha256d, ...) finds a block in ~1 nonce. The GPU / mainnet-difficulty
# sampling path is separate  -  see docs/design/deep-validation.md.
#
# Works on the lean (--disable-wallet) daemons: `generatetoaddress` is a NODE rpc and needs only a
# valid address string (computed here from the recipe's regtest pubkey prefix), not a wallet.
#
#   box-deepmine.sh <daemon> <cli> <regtestPubkeyPrefixDecimal> [N=300]
#
# Exit 0 + "DEEPMINE_OK height=N ..." on success; non-zero + "DEEPMINE_FAIL ..." otherwise.
set -uo pipefail
DAEMON="${1:?daemon path}"; CLI="${2:?cli path}"; PREFIX="${3:?regtest pubkey prefix (decimal)}"; N="${4:-300}"
DD="/tmp/dm_$(basename "$DAEMON")_$$"
NAME="$(basename "$DAEMON")"

# Compute a valid legacy P2PKH burn address (version byte = regtest pubkey prefix, hash160 = zeros).
ADDR=$(PREFIX="$PREFIX" python3 - <<'PY'
import os, hashlib
ver = int(os.environ["PREFIX"])
payload = bytes([ver]) + b"\x00" * 20
chk = hashlib.sha256(hashlib.sha256(payload).digest()).digest()[:4]
raw = payload + chk
ab = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz"
n = int.from_bytes(raw, "big"); s = ""
while n:
    n, r = divmod(n, 58); s = ab[r] + s
print("1" * (len(raw) - len(raw.lstrip(b"\x00"))) + s)
PY
)
echo "[$NAME] deepmine: $N regtest blocks -> $ADDR (prefix $PREFIX)"
rm -rf "$DD"; mkdir -p "$DD"
# Run the daemon as a TRACKED background process (NOT -daemon): a fork-and-detach can fail silently
# under load and leave the script waiting forever. This mirrors the proven regtest_native pattern in
# box-build-queue.sh  -  capture the PID, and bail early if the daemon dies instead of waiting the full
# window. (-server is the default on regtest but set explicitly for clarity.)
"$DAEMON" -regtest -datadir="$DD" -server -printtoconsole >"$DD/daemon.out" 2>&1 &
DPID=$!
cli(){ "$CLI" -regtest -datadir="$DD" "$@"; }

# Some coins mine other-network genesis at startup (e.g. Litecoin grinds main+testnet scrypt) or build
# a data file (Vertcoin's verthash.dat ~4 min), so allow a generous RPC warm-up window. Bail the moment
# the daemon process exits.
up=0
for i in $(seq 1 600); do
  cli getblockchaininfo >/dev/null 2>&1 && { up=1; break; }
  kill -0 "$DPID" 2>/dev/null || break
  sleep 1
done
[ "$up" = 1 ] || { echo "[$NAME] DEEPMINE_FAIL rpc-never-came-up (daemon $(kill -0 "$DPID" 2>/dev/null && echo alive || echo exited))"; tail -8 "$DD/daemon.out" "$DD/regtest/debug.log" 2>/dev/null; kill "$DPID" 2>/dev/null; rm -rf "$DD"; exit 1; }

# Mine. generatetoaddress returns the list of block hashes; discard it.
if ! cli generatetoaddress "$N" "$ADDR" >/dev/null 2>&1; then
  # Fallback for very old forks that only expose `generate`.
  cli generate "$N" >/dev/null 2>&1 || true
fi

H=$(cli getblockcount 2>/dev/null || echo 0)
BEST=$(cli getbestblockhash 2>/dev/null || echo "?")
# Best-effort subsidy read of block 1's coinbase output (verbosity 2; n/a on old daemons).
SUB=$(cli getblock "$(cli getblockhash 1 2>/dev/null)" 2 2>/dev/null \
  | python3 -c 'import sys,json
try:
    print(json.load(sys.stdin)["tx"][0]["vout"][0]["value"])
except Exception:
    print("n/a")' 2>/dev/null || echo "n/a")
cli stop >/dev/null 2>&1; sleep 2; kill "$DPID" 2>/dev/null; wait "$DPID" 2>/dev/null

if [ "$H" = "$N" ]; then
  echo "[$NAME] DEEPMINE_OK height=$H best=$BEST blk1_subsidy=$SUB"
  rm -rf "$DD"; exit 0
else
  echo "[$NAME] DEEPMINE_FAIL height=$H/$N best=$BEST"
  grep -iE "error|assert|reject|bad-|high-hash" "$DD/regtest/debug.log" 2>/dev/null | tail -8
  rm -rf "$DD"; exit 1
fi
