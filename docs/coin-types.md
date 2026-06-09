# Coin types

CoinCreators supports four coin families. Each has a dedicated generator, a pinned base
version, and its own genesis approach. The recipe field `base` selects the generator;
`algorithm` must match the base.

For the full recipe field reference see [`RECIPE-REFERENCE.md`](RECIPE-REFERENCE.md). For CLI
usage see [`USING-COINCREATORS.md`](USING-COINCREATORS.md). For the build guide see
[`BUILDING.md`](BUILDING.md).

---

## PoW — Bitcoin v29.1 (`base: "Bitcoin"`)

**Algorithm:** `sha256d` (double SHA-256)

**Pinned tag:** `v29.1`
(commit `fd784f277427aea7b25a8cdcd328b18a9fa64c0d`, recorded in `templates/bases/manifest.json`)

**Clone command:**

```bash
git clone --depth 1 --branch v29.1 https://github.com/bitcoin/bitcoin base-bitcoin
```

**Sample recipe:** `samples/mvp-moon.json`

### What the generator does

1. Copies the entire Bitcoin v29.1 source tree into `--out`.
2. Mines a fresh genesis block for each of the three networks (main / testnet / regtest) in
   managed C# code, using the same SHA-256d library that underpins the genesis golden-vector tests.
3. Patches `src/kernel/chainparams.cpp`: magic bytes, ports, address prefixes, bech32 HRP,
   genesis coinbase message and pubkey, `powLimit`, the `CreateGenesisBlock` call and asserts,
   seed nodes (cleared), and optionally economics/difficulty/checkpointing knobs.
4. Patches `src/chainparamsbase.cpp`: RPC ports.
5. Patches `src/CMakeLists.txt` (binary output names) and `src/common/args.cpp` (conf filename,
   data directories) with the coin's branding.
6. Optionally patches `src/validation.cpp` (`GetBlockSubsidy`) and `src/consensus/amount.h`
   (`MAX_MONEY`) for the economics knobs.
7. Writes `genesis.json` (mined constants per network) and `COIN.md` (human-readable summary).
8. Also updates the signet asserts for consistency (signet is never run but still compiles).

**Genesis approach:** managed mine. The foundry computes the exact genesis hash in C# — no
C++ toolchain is needed to generate a coin. The daemon's startup `assert` on the genesis hash
is pre-filled with the mined value.

### Binary names produced

Derived from `branding.binaryName` (or from `identity.name`). For a recipe with
`identity.name: "MoonCoin"` and no `branding` block:

| Binary | Name |
|--------|------|
| Daemon | `mooncoind` |
| CLI | `mooncoin-cli` |
| Qt GUI | `mooncoin-qt` |
| Tx tool | `mooncoin-tx` |
| Util | `mooncoin-util` |
| Wallet tool | `mooncoin-wallet` |

Binary names are set via CMake `OUTPUT_NAME` properties appended to `src/CMakeLists.txt`.
Build targets keep the original `bitcoind` / `bitcoin-cli` names, so `--target bitcoind` still
works.

### Build system

CMake. Networks available: main / testnet / regtest / signet (signet is never run but still
compiles). testnet4 is left untouched.

### Runtime notes

Bitcoin-base coins use full CMake builds with optional wallet and Qt GUI. The macOS CI job
builds with GUI (`-DBUILD_GUI=ON`) and wallet enabled; the Linux CI job disables both for a
lean daemon. See [`CI.md`](CI.md) and [`BUILDING.md`](BUILDING.md).

### Supported recipe knobs (all Tier 1)

All economics, difficulty, and checkpointing knobs are supported. See the
[capability matrix](RECIPE-REFERENCE.md#capability-matrix) for field-by-field detail.

---

## Masternode — Dash v23.1.3 (`base: "Dash"`)

**Algorithm:** `x11` (chained 11-hash PoW)

**Pinned tag:** `v23.1.3`

**Clone command:**

```bash
git clone --depth 1 --branch v23.1.3 https://github.com/dashpay/dash base-dash
```

**Sample recipe:** `samples/mvp-moondash.json`

### What the generator does

1. Copies the Dash v23.1.3 source tree into `--out`.
2. Patches `src/chainparams.cpp` globally (genesis coinbase message, genesis output pubkey hex)
   and per-network (magic bytes, P2P port, base58 address prefixes, genesis reward, masternode
   payment start height).
3. Injects a self-mining loop (via `GenesisH0`) into every genesis-hash assert, so the **daemon
   mines its own X11 genesis on first start** — X11's `GetHash()` cannot be computed in managed C#.
4. Renames the autotools binaries in `src/Makefile.am` via `MakefileProgramRenamer`.
5. Writes `genesis-mining.json` (inputs for the daemon's self-mining loop) and `COIN.md`.

**Genesis approach:** compile-and-mine (daemon-mined). The generator does not produce a
`genesis.json` with pre-computed hashes. On first start each network prints a `GENESISMINE` line
on stderr with the mined hash and nonce. These should be pinned in the recipe's
`checkpointing.static` for production use.

### Binary names produced

For `branding.binaryName: "mooncoin-masternode"`:

| Binary | Name |
|--------|------|
| Daemon | `mooncoin-masternoded` |
| CLI | `mooncoin-masternode-cli` |
| Tx tool | `mooncoin-masternode-tx` |

Note the `d` suffix on the daemon name: the branding appends `d` to the binary stem **verbatim**,
so `mooncoin-masternode` produces `mooncoin-masternoded` (the daemon), `mooncoin-masternode-cli`,
and `mooncoin-masternode-tx`. The stem is never altered — a trailing `e` is kept (e.g. `moondash`
→ `moondashd`).

### Build system

Autotools (`./autogen.sh && ./configure && make`). Dash v23.1.3 builds on a modern gcc
(ubuntu-latest, no container required). Dash has **four** network classes
(main / testnet / devnet / regtest); the recipe supplies three — devnet reuses the testnet
identity values.

Dash has **no SegWit bech32 HRP** — set `bech32Hrp: ""` in every network.

### Runtime notes

Masternode collateral (1000 COIN) is enforced via DIP3/ProTx (EvoDB), not a single chainparams
constant, and is left at the Dash default. The masternode payment start height is pulled to block
240 on main/testnet/devnet (regtest already ships 240) so a fresh chain pays masternodes quickly.

### Supported recipe knobs

Economics: `blockTargetSpacingSeconds`, `subsidyHalvingIntervalBlocks`.
Difficulty: `powTargetTimespanSeconds`, `allowMinDifficultyBlocks`, `noRetargeting`.
Checkpointing: `static`.
**Not supported:** `initialBlockRewardSatoshis`, `maxMoneySatoshis`, `maxReorgDepth`.

---

## PoS — PIVX v5.6.1 (`base: "Pivx"`)

**Algorithm:** `quark` (Quark PoW; PIVX is Proof-of-Stake at runtime after the PoS activation height)

**Pinned tag:** `v5.6.1`

**Clone command:**

```bash
git clone --depth 1 --branch v5.6.1 https://github.com/PIVX-Project/PIVX base-pivx
```

**Sample recipe:** `samples/mvp-moonstake.json`

### What the generator does

1. Copies the PIVX v5.6.1 source tree.
2. Patches `src/chainparams.cpp` globally (genesis message, genesis output pubkey hex) and
   per-network (magic bytes, P2P port, base58 address prefixes, Sapling bech32 HRP, genesis
   reward). Optionally replaces the mainnet `mapCheckpoints` block.
3. Pulls `UPGRADE_POS.nActivationHeight` to 201 on mainnet so a fresh chain stakes quickly.
4. Injects a self-mining loop (via `GenesisH0`) — Quark's `GetHash()` cannot be computed in
   managed C#.
5. Optionally patches `src/validation.cpp` (`GetBlockValue`) when `initialBlockRewardSatoshis`
   is set, replacing the waterfall schedule with a simplified single-reward function.
6. Optionally patches `DEFAULT_MAX_REORG_DEPTH` in `src/consensus/consensus.h`.
7. Renames autotools binaries in `src/Makefile.am`.
8. Writes `genesis-mining.json` and `COIN.md`.

**Genesis approach:** compile-and-mine (daemon-mined). Same as Dash — the genesis hash is not
known until the daemon runs.

### Binary names produced

For `branding.binaryName: "mooncoin-stake"`:

| Binary | Name |
|--------|------|
| Daemon | `mooncoin-staked` |
| CLI | `mooncoin-stake-cli` |
| Tx tool | `mooncoin-stake-tx` |

### Build system

Autotools. PIVX v5.6.1 requires an old toolchain (gcc-9, boost 1.71, OpenSSL 1.1). In CI it
builds inside an `ubuntu:20.04` Docker container. The wallet must stay enabled
(`--enable-wallet --with-incompatible-bdb`) because the masternode RPC references the wallet.

PIVX is Zcash-derived and uses **Sapling shielded transactions**. At runtime the daemon requires
the Sapling parameter files (`sapling-spend.params`, `sapling-output.params`) from the bundled
`params/` directory. In CI these are copied to `~/.pivx-params` before the smoke test. For a
production deployment, distribute the Sapling params with the coin.

The `bech32Hrp` field is used for the **Sapling payment-address HRP** (not SegWit segwit), so it
is required even though PIVX has no native SegWit. Use a short string (e.g. `"ms"` for mainnet,
`"mstestsapling"` for testnet/regtest as in the sample).

### Supported recipe knobs

Economics: `blockTargetSpacingSeconds`, `initialBlockRewardSatoshis`, `maxMoneySatoshis`.
Difficulty: `allowMinDifficultyBlocks`, `noRetargeting`.
Checkpointing: `static` (mainnet only), `maxReorgDepth`.
**Not supported:** `subsidyHalvingIntervalBlocks`, `powTargetTimespanSeconds`.

---

## Token/Asset — Ravencoin v4.6.1 (`base: "Ravencoin"`)

**Algorithm:** `x16r` (X16R — randomised 16-hash chain)

**Pinned tag:** `v4.6.1`

**Clone command:**

```bash
git clone --depth 1 --branch v4.6.1 https://github.com/RavenProject/Ravencoin base-raven
```

**Sample recipe:** `samples/mvp-moontoken.json`

### What the generator does

1. Copies the Ravencoin v4.6.1 source tree.
2. Patches `src/chainparams.cpp` globally (genesis message, genesis output pubkey hex) and
   per-network (magic bytes, P2P port, base58 address prefixes, genesis reward). Lowers
   `nAssetActivationHeight` to 10 on main/testnet so the asset layer is usable on a fresh chain.
3. Normalises Ravencoin's inconsistent genesis assert syntax (mainnet omits `0x`; regtest has a
   stray trailing space) before injecting the self-mining loop.
4. Forces `nKAWPOWActivationTime = 0xFFFFFFFF` in the mining-loop preamble. Ravencoin's
   `GetHash()` returns KAWPOW unless `nTime < nKAWPOWActivationTime`, but that global is
   initialised later in the chainparams constructor than the injected loop runs. Without the
   preamble, genesis would be mined with KAWPOW then validated with X16R — a mismatch the daemon
   would reject. Setting it high ensures both mining and validation use X16R consistently.
5. Injects the self-mining loop — X16R cannot be computed in managed C#.
6. Optionally patches `src/validation.cpp` (`GetBlockSubsidy` base literal) and per-network
   economics/difficulty/checkpoint knobs.
7. Renames autotools binaries in `src/Makefile.am`.
8. Writes `genesis-mining.json` and `COIN.md`.

**Genesis approach:** compile-and-mine (daemon-mined). Same as Dash and PIVX.

### Binary names produced

For `branding.binaryName: "mooncoin-token"`:

| Binary | Name |
|--------|------|
| Daemon | `mooncoin-tokend` |
| CLI | `mooncoin-token-cli` |
| Tx tool | `mooncoin-token-tx` |

### Build system

Autotools. Ravencoin v4.6.1 also requires the old toolchain (ubuntu:20.04 container in CI). The
wallet stays enabled for the asset-layer RPC. The `--without-miniupnpc` flag is required to
sidestep a configure failure.

Ravencoin has **no SegWit bech32 HRP**. The `bech32Hrp` field in the recipe is accepted but
**not patched** — set it to any value (the sample re-uses the same strings as the PoW sample for
convenience) and it is silently ignored by the Ravencoin generator.

### Supported recipe knobs

Economics: `blockTargetSpacingSeconds`, `subsidyHalvingIntervalBlocks`,
`initialBlockRewardSatoshis`.
Difficulty: `powTargetTimespanSeconds`, `allowMinDifficultyBlocks`, `noRetargeting`.
Checkpointing: `static` (main/testnet only; regtest always gets an empty block).
**Not supported:** `maxMoneySatoshis`, `maxReorgDepth`.

---

## Status / roadmap

All four coin types (PoW, Masternode, PoS, Token) are working end-to-end and are proven in CI:
every type generates, compiles, and accepts its freshly-mined genesis on the correct network.

Items not yet implemented:

- **Multi-algorithm PoW for Bitcoin base**: only `sha256d` is managed-mined today; the catalogue
  registers `x11`, `quark`, and `x16r` as compile-mined stubs but the Bitcoin generator does not
  use them. Scrypt, X11, X16R, RandomX, Yespower, Ghostrider, CryptoNight, NeoScrypt, Argon2d are
  planned.
- **Qt GUI for Dash, PIVX, Ravencoin**: autotools builds disable the GUI in CI
  (`--without-gui`). Native Qt builds for these bases are not tested.
- **Windows and macOS builds for Dash, PIVX, Ravencoin**: the Windows cross-compile and macOS
  native build are proven only for the Bitcoin (CMake) base. The autotools bases have not been
  cross-compiled for Windows or built natively on macOS.
- **Lottery/bingo blocks** (`rewards.lottery`): Tier-2, parsed but not implemented in any
  generator. See [`design/configurable-knobs.md`](design/configurable-knobs.md).
- **Contract generators** (EVM, service, native-asset, Bitcoin-script): planned, not started.
