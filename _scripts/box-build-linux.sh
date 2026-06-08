set -euo pipefail
export PATH="$HOME/.dotnet:$PATH"

echo "===STAGE clone-bitcoin==="
if [ ! -d "$HOME/base-bitcoin/.git" ]; then
  git clone --depth 1 --branch v29.1 https://github.com/bitcoin/bitcoin.git "$HOME/base-bitcoin"
else
  echo "already cloned"
fi

echo "===STAGE generate==="
rm -rf "$HOME/out/moon"
dotnet run -c Release --project "$HOME/CoinCreators/src/CoinCreators.Cli" -- \
  new --recipe "$HOME/CoinCreators/samples/mvp-moon.json" --base "$HOME/base-bitcoin" --out "$HOME/out/moon"

echo "===STAGE cmake-configure==="
cmake -B "$HOME/out/moon/build" -S "$HOME/out/moon" \
  -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF

echo "===STAGE cmake-build (j28)==="
cmake --build "$HOME/out/moon/build" -j28 --target bitcoind

echo "===STAGE smoke==="
BIND="$HOME/out/moon/build/bin"
mkdir -p "$HOME/rt"
"$BIND/bitcoind" -regtest -datadir="$HOME/rt" -daemon -fallbackfee=0.0001
up=0
for _ in $(seq 1 30); do
  if "$BIND/bitcoin-cli" -regtest -datadir="$HOME/rt" getblockchaininfo >/dev/null 2>&1; then up=1; break; fi
  sleep 2
done
if [ "$up" != "1" ]; then echo "FAIL: daemon did not come up"; tail -30 "$HOME/rt/regtest/debug.log" || true; exit 1; fi
GOT="$("$BIND/bitcoin-cli" -regtest -datadir="$HOME/rt" getbestblockhash)"
EXP="$(python3 -c "import json,os;print(json.load(open(os.path.expanduser('~/out/moon/genesis.json')))['regtest']['hash'])")"
"$BIND/bitcoin-cli" -regtest -datadir="$HOME/rt" stop || true
echo "regtest best block: $GOT"
echo "expected genesis:   $EXP"
if [ "$GOT" = "$EXP" ]; then echo "===SMOKE OK: linux bitcoind built and accepted its mined genesis==="; else echo "FAIL: genesis mismatch"; exit 1; fi
echo "===BINARY==="
ls -la "$BIND/bitcoind"
file "$BIND/bitcoind"
