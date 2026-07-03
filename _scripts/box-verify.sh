set -uo pipefail
BIND="$HOME/out/moon/build/bin"
DATADIR="$HOME/rt"

# Ensure the daemon is up (restart if the smoke step already stopped it).
if ! "$BIND/bitcoin-cli" -regtest -datadir="$DATADIR" getblockchaininfo >/dev/null 2>&1; then
  "$BIND/bitcoind" -regtest -datadir="$DATADIR" -daemon -fallbackfee=0.0001 >/dev/null 2>&1
  for _ in $(seq 1 40); do
    "$BIND/bitcoin-cli" -regtest -datadir="$DATADIR" getblockchaininfo >/dev/null 2>&1 && break
    sleep 1
  done
fi

echo "=== chain info ==="
"$BIND/bitcoin-cli" -regtest -datadir="$DATADIR" getblockchaininfo \
  | python3 -c 'import sys,json;d=json.load(sys.stdin);print("chain      ",d["chain"]);print("blocks     ",d["blocks"]);print("bestblock  ",d["bestblockhash"])'

GOT="$("$BIND/bitcoin-cli" -regtest -datadir="$DATADIR" getbestblockhash 2>/dev/null)"
EXP="$(python3 -c 'import json,os;print(json.load(open(os.path.expanduser("~/out/moon/genesis.json")))["regtest"]["hash"])')"
echo "best block : $GOT"
echo "mined gen  : $EXP"
if [ "$GOT" = "$EXP" ]; then echo "RESULT: VERIFY_OK  -  daemon serves its own mined genesis"; else echo "RESULT: MISMATCH"; fi

"$BIND/bitcoin-cli" -regtest -datadir="$DATADIR" stop >/dev/null 2>&1 || true
echo "=== binary ==="
file "$BIND/bitcoind" | sed 's/,.*//'
du -h "$BIND/bitcoind" | cut -f1
