# CoinCreators MVP — shared build contract

Two work-streams are being built in parallel against this contract. Do **not** change the
shapes here without coordination — the CLI (stream A) and the CI workflow (stream B) meet
exactly at these interfaces.

## Recipe (input)

JSON, schema `coincreators-recipe/v1`. Canonical sample: `samples/mvp-moon.json`. Shape:

- `identity`: `{ name, ticker, pszTimestamp, genesisPubKeyHex }` — `genesisPubKeyHex` is a
  65-byte uncompressed pubkey (130 hex chars, `04`-prefixed); the genesis output is unspendable
  so it is not curve-validated.
- `base`: `"Bitcoin"` (only base for the MVP). `baseVersion`: `"v29.1"`.
- `algorithm`: `"sha256d"`.
- `genesisRewardSatoshis`: integer.
- `networks`: object with keys `main`, `testnet`, `regtest`. Each:
  `{ nTime (uint), nBits ("0x........"), magicBytes ("8 hex chars"), p2pPort, rpcPort,
     bech32Hrp, pubkeyAddressPrefix, scriptAddressPrefix, secretKeyPrefix }`.

## CLI (stream A delivers, stream B invokes)

`coincreators` is a `dotnet` tool (project `CoinCreators.Cli`). Commands:

- `coincreators new --recipe <recipe.json> --base <path-to-bitcoin-source-tree> --out <dir>`
  Copies the base tree to `<dir>`, mines genesis for each network with `CoinCreators.Genesis`,
  patches `src/kernel/chainparams.cpp` and `src/chainparamsbase.cpp`, and writes `<dir>/COIN.md`
  summarising the mined constants. Exit 0 on success; non-zero with a clear diagnostic if any
  patch anchor is not found exactly as expected (fail loud — never silently skip).
- `coincreators validate --recipe <recipe.json>` — validate only; exit 0/1.
- `coincreators algos` — list registered algorithms.

The published binary must be invokable in CI as either `dotnet run --project src/CoinCreators.Cli --`
or a built `coincreators` executable. Stream B will use `dotnet run --project src/CoinCreators.Cli -- new ...`.

## Generated tree (output) — must be buildable as-is

`<out>` is a **complete copy** of the Bitcoin v29.1 source tree with only the chain-identity
files patched. Stream B builds it on Ubuntu with:

```
cmake -B build -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
cmake --build build -j"$(nproc)" --target bitcoind
```

Binaries are NOT renamed for the MVP: the daemon is `build/bin/bitcoind`, cli `build/bin/bitcoin-cli`.
Smoke test (stream B): start `bitcoind -regtest -datadir=<tmp> -printtoconsole -server`, then
`bitcoin-cli -regtest getblockchaininfo` and assert the reported `bestblockhash` equals the
regtest genesis hash printed in `<out>/COIN.md` (a fresh node's best block IS the genesis).

## chainparams.cpp anchors (Bitcoin v29.1 — pinned, stable)

Reference copy: `templates/bases/_reference/v29.1/src/kernel/chainparams.cpp`. Patch these,
**region-scoped per network class** (`class CMainParams` / `class CTestNetParams` /
`class CRegTestParams`). Leave `testnet4` and `signet` untouched (they still compile; unused).

Per network, replace:
- `consensus.powLimit = uint256{"..."}` → 64-hex of `target(nBits)` (big-endian).
- The shared `pszTimestamp` string literal in the 2-arg `CreateGenesisBlock` helper (one global edit).
- The genesis output pubkey hex in that same helper (one global edit).
- `genesis = CreateGenesisBlock(<nTime>, <minedNonce>, <nBits>, 1, <reward>)`.
- `assert(consensus.hashGenesisBlock == uint256{"..."})` → mined block hash.
- `assert(genesis.hashMerkleRoot == uint256{"..."})` → mined merkle root.
- `pchMessageStart[0..3]` → the four magic bytes.
- `nDefaultPort` → `p2pPort`.
- `base58Prefixes[PUBKEY_ADDRESS|SCRIPT_ADDRESS|SECRET_KEY]` → the prefixes.
- `bech32_hrp = "..."`.
- `vSeeds` block → `vSeeds.clear();` and `vFixedSeeds = ...` → `vFixedSeeds.clear();`
  (a new chain has no seeds; prevents the node dialing Bitcoin's DNS seeds).

In `src/chainparamsbase.cpp`, replace the per-chain RPC ports in `CreateBaseChainParams`
(main `8332`, testnet3 `18332`, regtest `18443`) with `rpcPort`.

Leave `checkpointData`, `chainTxData`, `m_assumeutxo_data` as-is — they do not block compile or
a fresh-chain startup.

### Correctness rules (non-negotiable)
- `powLimit(network) = target(network.nBits)` uniformly, computed from nBits (reuse
  `GenesisMiner.CompactToTarget`). Genesis is mined to satisfy that same target, so the daemon's
  `CheckProofOfWork` passes on startup.
- Genesis hash/merkle written into the asserts are produced by `CoinCreators.Genesis` (already
  proven against real Bitcoin genesis in `tests/CoinCreators.Genesis.Tests`). Reuse that library;
  do not re-implement serialization.
- Every patch is match-exactly-once within its region; a missing anchor is a hard error.
