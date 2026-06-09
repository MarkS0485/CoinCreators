# Using CoinCreators

A user guide for the `coincreators` command-line tool — the .NET 10 "coin foundry"
that turns a recipe into a complete, buildable cryptocurrency daemon source tree.

For the big-picture overview of the project, see [`../README.md`](../README.md). For the
exhaustive recipe field reference, see [`RECIPE-REFERENCE.md`](RECIPE-REFERENCE.md).

## Table of contents

1. [Overview](#1-overview)
2. [Install / run the CLI](#2-install--run-the-cli)
3. [Commands](#3-commands)
   - [`new`](#new--generate-a-coin)
   - [`validate`](#validate--check-a-recipe)
   - [`algos`](#algos--list-algorithms)
   - [Exit codes](#exit-codes)
4. [The recipe](#4-the-recipe)
5. [End-to-end workflow](#5-end-to-end-workflow)
6. [What gets generated](#6-what-gets-generated)
7. [Troubleshooting](#7-troubleshooting)
8. [Roadmap / not yet implemented](#8-roadmap--not-yet-implemented)

---

## 1. Overview

CoinCreators reads a JSON **recipe** and produces a complete, compilable coin daemon source
tree for one of four coin types: Proof-of-Work (Bitcoin v29.1), Masternode (Dash v23.1.3),
Proof-of-Stake (PIVX v5.6.1), or Token/Asset (Ravencoin v4.6.1). For each type it copies the
base chain, rewrites the chain identity (magic bytes, ports, address prefixes, bech32 HRP, the
genesis coinbase message), and either mines a fresh genesis block in managed C# (Bitcoin/sha256d
only) or injects a self-mining loop so the daemon mines its own genesis on the build box
(Dash/X11, PIVX/Quark, Ravencoin/X16R).

The foundry is fully standalone — no dependency on any external crypto library. It runs on
Windows or any .NET 10 host. Compiling the generated C++ daemon is a separate Linux/Docker job
— see [step 5](#5-end-to-end-workflow) and [`CI.md`](CI.md).

---

## 2. Install / run the CLI

CoinCreators is a .NET 10 console app (`AssemblyName` and `ToolCommandName` both
`coincreators`). There are two ways to invoke it; the rest of this guide shows both styles
consistently.

### Run from source with `dotnet run`

No install required — run the CLI project directly. Everything after `--` is passed to the
tool:

```bash
dotnet run --project src/CoinCreators.Cli -- <command> [options]
```

For example:

```bash
dotnet run --project src/CoinCreators.Cli -- validate --recipe samples/mvp-moon.json
```

### Build the solution

```bash
dotnet build CoinCreators.slnx
```

This builds every project under the strict ruleset (`TreatWarningsAsErrors`, analyzers,
checked arithmetic). To also run the test suite (the genesis golden-vector tests prove the
serialization reproduces Bitcoin's real genesis hashes):

```bash
dotnet test CoinCreators.slnx --filter "Category!=Slow"
```

The `Category=Slow` test mines Bitcoin's *mainnet-difficulty* genesis from nonce 0
(~2 billion hashes, ~15 minutes single-threaded) and is excluded by default. Run it
explicitly with `dotnet test --filter "Category=Slow"` if you want it.

### Install as a global tool (`coincreators`)

The CLI project sets `PackAsTool` with command name `coincreators`, so it can be packed and
installed as a .NET tool. Once installed it is on `PATH` and invoked simply as
`coincreators`:

```bash
dotnet pack src/CoinCreators.Cli -c Release -o ./nupkg
dotnet tool install --global --add-source ./nupkg coincreators
coincreators validate --recipe samples/mvp-moon.json
```

> Throughout this guide, any `coincreators <command>` line is equivalent to
> `dotnet run --project src/CoinCreators.Cli -- <command>`.

---

## 3. Commands

Running `coincreators` with no arguments (or `-h` / `--help` / `help`) prints usage:

```text
coincreators — a from-scratch coin foundry

Usage:
  coincreators new --recipe <recipe.json> --base <bitcoin-source-tree> --out <dir>
  coincreators validate --recipe <recipe.json>
  coincreators algos
  coincreators address-prefix <char>   (e.g. M — solves the base58 version byte)
```

Options are passed as `--name value` pairs (space-separated; `--name=value` is not
supported). Order does not matter.

### `new` — generate a coin

Generate a complete, buildable coin source tree from a recipe.

**Synopsis**

```bash
coincreators new --recipe <recipe.json> --base <bitcoin-source-tree> --out <dir>
```

**Options**

| Flag | Required | Description |
|------|----------|-------------|
| `--recipe <f>` | yes | Path to the recipe JSON (`coincreators-recipe/v1`). |
| `--base <dir>` | yes | Path to an unpacked **Bitcoin v29.1** source tree (the fork base). |
| `--out <dir>` | yes | Output directory for the generated tree. Created if absent. |

**What it does**

1. Loads and parses the recipe.
2. Copies the entire `--base` tree into `--out` (the `.git` directory is skipped).
3. Mines a fresh genesis block for each network (`main`, `testnet`, `regtest`).
4. Patches `src/kernel/chainparams.cpp` and `src/chainparamsbase.cpp` with the new chain
   identity and mined genesis constants.
5. Writes `COIN.md` (human-readable summary) and `genesis.json` (mined constants) into
   `--out`.

If any of `--recipe`, `--base`, or `--out` is missing, the command fails with a usage
error (exit `2`). If a patch anchor cannot be found exactly once in its region (typically
because the base tree is not v29.1), generation fails loudly (exit `1`) rather than
silently producing a broken tree.

**Example**

```bash
coincreators new --recipe samples/mvp-moon.json --base base-bitcoin --out out/moon
```

**Example output**

```text
Generated MoonCoin (MOON) into out/moon
  main     genesis 000000... (nonce 12345)
  testnet  genesis 000000... (nonce 67890)
  regtest  genesis 0f1e2d... (nonce 2)
  2334 files written; build with cmake (see docs/CI.md).
```

(The exact genesis hashes, nonces and file count depend on your recipe and base tree.)

### `validate` — check a recipe

Validate a recipe without generating anything. Useful as a fast pre-flight before a `new`
run or in CI.

**Synopsis**

```bash
coincreators validate --recipe <recipe.json>
```

**Options**

| Flag | Required | Description |
|------|----------|-------------|
| `--recipe <f>` | yes | Path to the recipe JSON to validate. |

**What it does**

Parses the recipe and runs every validation rule (see
[`RECIPE-REFERENCE.md`](RECIPE-REFERENCE.md#validation-rules)). On success it prints `OK`
and exits `0`. On failure it prints one structured diagnostic per problem to **stderr** and
exits `1`.

**Example — valid recipe**

```bash
coincreators validate --recipe samples/mvp-moon.json
```

```text
OK: MoonCoin recipe is valid.
```

**Example — invalid recipe** (diagnostics go to stderr, format `SEVERITY code: message`):

```text
ERROR identity.genesisPubKeyHex: must be a 130-hex-char uncompressed public key starting with '04'
ERROR networks.main.magicBytes: must be exactly 8 hex characters (4 bytes)
ERROR networks.main.p2pPort: port 0 is out of range (1..65535)
```

### `algos` — list algorithms

List the proof-of-work algorithms the foundry knows about. Takes no options.

**Synopsis**

```bash
coincreators algos
```

**Example output**

```text
Algorithms:
  sha256d    ClassicGpu    SHA-256d (double SHA-256)
  x11        ClassicGpu    X11 (Dash)
  quark      ClassicGpu    Quark (PIVX)
  x16r       AsicResistant X16R (Ravencoin)
```

The columns are the recipe `algorithm` id, the algorithm's design class, and its display name.
`sha256d` is the only algorithm mined in managed code. `x11`, `quark`, and `x16r` are registered
so recipes validate correctly; their genesis is mined by the daemon at build time.

### `address-prefix` — solve a base58 version byte

Solve the base58 version byte that makes every P2PKH / P2SH address on the chain start with a
desired leading character.

**Synopsis**

```bash
coincreators address-prefix <char>
```

**Example — character found**

```bash
coincreators address-prefix M
```

```text
Leading 'M'  ->  base58 version byte 50 (0x32)
  set as pubkeyAddressPrefix / scriptAddressPrefix in the recipe network(s).
  example address (zero hash): M...
```

Copy the byte into the recipe (`pubkeyAddressPrefix: 50`), or use the shorthand directly
(`pubkeyLeadingChar: "M"`).

**Example — character not found** (exits `1`):

```text
No chain-wide address can start with '0'.
Only the FIRST character is a chain parameter (set by the base58 version byte);
'0', 'O', 'I', 'l' are not in the base58 alphabet, and some characters only occur
as unstable boundary cases. A multi-character prefix like "M00n" is a per-address
wallet vanity grind, not a chain setting.
```

Only the **first** character of a base58 address is a chain-wide parameter (identical for every
address on the chain). The following characters depend on the per-address hash and cannot be set
at the chain level.

### Exit codes

The CLI uses three exit codes:

| Code | Meaning | When |
|------|---------|------|
| `0` | Success | A command completed: `new` generated the tree, `validate` found no problems, `algos`/`help` ran. |
| `1` | Operation failure | `new` failed during generation (e.g. a patch anchor was not found), or `validate` found one or more problems. |
| `2` | Usage error | Unknown command, or a required option was missing; also any caught `IOException` / `FormatException` / `KeyNotFoundException` / `InvalidOperationException` (e.g. recipe file not found, malformed JSON, unknown algorithm). The message is printed to stderr as `error: <message>`. |

---

## 4. The recipe

A recipe is a single JSON document (schema `coincreators-recipe/v1`) describing the coin's
identity, the base chain and algorithm, the genesis reward, and the three networks. The
canonical sample is [`samples/mvp-moon.json`](../samples/mvp-moon.json), annotated below.
For the complete field-by-field reference and all constraints, see
[`RECIPE-REFERENCE.md`](RECIPE-REFERENCE.md).

```jsonc
{
  "schema": "coincreators-recipe/v1",          // schema marker (informational)
  "identity": {
    "name": "MoonCoin",                         // coin name (required)
    "ticker": "MOON",                           // ticker symbol
    "pszTimestamp": "MoonCoin 08/Jun/2026 a from-scratch SHA-256d demonstration coin",
                                                // genesis coinbase message (required)
    "genesisPubKeyHex": "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f"
                                                // 130-hex uncompressed pubkey, '04'-prefixed
  },
  "base": "Bitcoin",                            // Bitcoin/Dash/Pivx/Ravencoin
  "baseVersion": "v29.1",                       // pinned base version (must match --base tree)
  "algorithm": "sha256d",                       // sha256d/x11/quark/x16r — must match base
  "genesisRewardSatoshis": 5000000000,          // genesis coinbase reward (must be > 0)
  "networks": {
    "main": {                                   // all three networks are required
      "nTime": 1733904000,                      // genesis block timestamp (unix, uint32)
      "nBits": "0x1e0ffff0",                    // compact difficulty target (hex)
      "magicBytes": "4d4f4e41",                 // p2p network magic, 8 hex chars = 4 bytes
      "p2pPort": 9333,                          // p2p listen port (1..65535)
      "rpcPort": 9332,                          // JSON-RPC port (1..65535)
      "bech32Hrp": "moon",                      // bech32 human-readable prefix
      "pubkeyAddressPrefix": 50,                // base58 P2PKH version byte (0..255)
      "scriptAddressPrefix": 5,                 // base58 P2SH version byte (0..255)
      "secretKeyPrefix": 178                    // base58 WIF version byte (0..255)
    },
    "testnet": {
      "nTime": 1733904000,
      "nBits": "0x1e0ffff0",
      "magicBytes": "4d4f4e54",
      "p2pPort": 19333,
      "rpcPort": 19332,
      "bech32Hrp": "tmoon",
      "pubkeyAddressPrefix": 111,
      "scriptAddressPrefix": 196,
      "secretKeyPrefix": 239
    },
    "regtest": {
      "nTime": 1733904000,
      "nBits": "0x207fffff",                    // very easy target ⇒ near-instant genesis
      "magicBytes": "4d4f4e52",
      "p2pPort": 19444,
      "rpcPort": 19443,
      "bech32Hrp": "rmoon",
      "pubkeyAddressPrefix": 111,
      "scriptAddressPrefix": 196,
      "secretKeyPrefix": 239
    }
  }
}
```

> The loader skips comments and tolerates trailing commas, so the annotated `jsonc` above
> parses as-is. For other coin types use `base: "Dash"` / `"Pivx"` / `"Ravencoin"` with the
> matching algorithm and `--base` tree. See [`coin-types.md`](coin-types.md).

---

## 5. End-to-end workflow

The foundry runs on Windows (or any .NET 10 host). Compiling the generated C++ daemon is a
Linux/Docker job — Bitcoin Core builds with CMake. Below is the full path from base tree to
a running regtest node.

### 1. Get a Bitcoin v29.1 base tree

The generator was written against Bitcoin Core **v29.1** (commit
`fd784f277427aea7b25a8cdcd328b18a9fa64c0d`, pinned in
`templates/bases/manifest.json`). Clone it shallowly at the tag:

```bash
git clone --depth 1 --branch v29.1 https://github.com/bitcoin/bitcoin base-bitcoin
```

### 2. Generate the coin

```bash
coincreators new --recipe samples/mvp-moon.json --base base-bitcoin --out out/moon
```

### 3. Inspect the output

```bash
cat out/moon/COIN.md       # human-readable summary of identity + mined genesis
cat out/moon/genesis.json  # the mined constants (hash/merkle/nonce/bits per network)
```

### 4. Build the daemon (Linux / WSL2 / Docker)

```bash
sudo apt-get install -y build-essential cmake pkgconf python3 libevent-dev libboost-dev
cmake -B out/moon/build -S out/moon \
  -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
cmake --build out/moon/build -j"$(nproc)" --target bitcoind
```

Binaries are not renamed in the MVP: the daemon is `out/moon/build/bin/bitcoind` and the
client is `out/moon/build/bin/bitcoin-cli`.

### 5. Regtest smoke check

Start a fresh regtest node and confirm its best block is the genesis the foundry mined — a
brand-new node's best block *is* its genesis:

```bash
out/moon/build/bin/bitcoind -regtest -datadir=/tmp/rt -daemon
out/moon/build/bin/bitcoin-cli -regtest -datadir=/tmp/rt getblockchaininfo
```

The reported `bestblockhash` should equal the `regtest` → `hash` value in
`out/moon/genesis.json`. If the daemon starts at all, it has already passed the startup
`assert` on its genesis hash and merkle root — the generated constants were correct.

### Cross-platform story (high level)

- **Linux** — native; the build commands above run directly.
- **Windows** — the generation host. Compiling the generated coin for Windows is done via
  Bitcoin's `depends` system + mingw cross-compilation (or simply build inside WSL2).
- **macOS** — native, or via CI.

The point of CI is that *a laptop never has to compile a C++ coin daemon*: GitHub Actions
(Ubuntu) generates the coin and compiles the real `bitcoind`, then runs the regtest smoke
test as the end-to-end correctness proof. See [`CI.md`](CI.md) for the full pipeline.

---

## 6. What gets generated

`--out` is a **complete copy** of the Bitcoin v29.1 source tree with only the chain-identity
files patched, plus two summary files written at the root. Everything else compiles
unchanged.

### Patched: `src/kernel/chainparams.cpp`

Region-scoped per network class (`class CMainParams` / `class CTestNetParams` /
`class CRegTestParams`), the generator rewrites:

- `consensus.powLimit` → the 64-hex target implied by that network's `nBits`
  (`powLimit == target(nBits)`, uniformly).
- The shared genesis coinbase message and output pubkey (two global edits to the 2-arg
  `CreateGenesisBlock` helper).
- `genesis = CreateGenesisBlock(nTime, minedNonce, nBits, 1, reward)`.
- `assert(consensus.hashGenesisBlock == ...)` and `assert(genesis.hashMerkleRoot == ...)`
  → the mined constants.
- `pchMessageStart[0..3]` → the four magic bytes.
- `nDefaultPort` → `p2pPort`.
- `base58Prefixes[PUBKEY_ADDRESS|SCRIPT_ADDRESS|SECRET_KEY]` → the prefixes.
- `bech32_hrp` → the HRP.
- Compiled-in fixed seed nodes are cleared (`vFixedSeeds.clear();`) so the new chain never
  dials Bitcoin's seeds (regtest already had none).

The `signet` asserts are recomputed for consistency (signet shares the genesis helper but
is never run), and `testnet4` is left untouched. Both still compile.

### Patched: `src/chainparamsbase.cpp`

The per-chain default RPC ports in `CreateBaseChainParams` (main `8332`, testnet3 `18332`,
regtest `18443`) are replaced with the recipe's `rpcPort` values.

### Written: `COIN.md`

A human-readable summary. Shape:

```markdown
# MoonCoin (MOON)

Generated by CoinCreators from Bitcoin v29.1 — algorithm `sha256d`.

Genesis coinbase: `MoonCoin 08/Jun/2026 a from-scratch SHA-256d demonstration coin`

## main
- genesis hash: `000000...`
- merkle root: `...`
- nonce: 12345
- nBits: 0x1e0ffff0
- magic: 4d4f4e41, p2p port: 9333, rpc port: 9332

## testnet
...

## regtest
...
```

### Written: `genesis.json`

The mined constants per network, suitable for scripting/CI assertions:

```json
{
  "main": {
    "hash": "000000...",
    "merkle": "...",
    "nonce": 12345,
    "bits": "0x1e0ffff0"
  },
  "testnet": { "hash": "...", "merkle": "...", "nonce": 67890, "bits": "0x1e0ffff0" },
  "regtest": { "hash": "...", "merkle": "...", "nonce": 2,     "bits": "0x207fffff" }
}
```

---

## 7. Troubleshooting

### `generation failed: ... patch ... anchor`

The most common cause is a **base tree that isn't Bitcoin v29.1**. The generator matches
each patch anchor exactly once in its region; if the base has drifted (a different version,
a modified `chainparams.cpp`, or an already-patched tree), the anchor won't be found and
generation aborts with a `patch` diagnostic (exit `1`) rather than emitting a half-patched,
non-building tree. Fix: re-clone the pinned v29.1 tag (see
[step 1](#1-get-a-bitcoin-v291-base-tree)) into a fresh `--out` directory.

### The daemon `assert`s on its genesis hash at startup

This should not happen with a tree produced by `new` — the foundry mines genesis with the
same library that the daemon recomputes, and writes the matching asserts. If you see it,
you are almost certainly running a tree that was **hand-edited after generation** or built
from a stale `--out`. Regenerate into a clean directory and rebuild.

### "Difficulty too hard" / `new` hangs while mining

Genesis is mined by incrementing the nonce until the PoW hash meets the target implied by
`nBits`. An **easy** `powLimit` (large target — e.g. regtest's `0x207fffff`) is found in a
handful of nonces; a **mainnet-difficulty** `nBits` (e.g. `0x1d00ffff`) can require billions
of hashes and minutes-to-much-longer to mine. For demonstrations, use an easy target such
as `0x1e0ffff0` (mainnet/testnet in the sample) or `0x207fffff` (regtest). If no nonce in
the 32-bit space satisfies the target, mining throws
`exhausted the 32-bit nonce space without meeting the target; raise the powLimit (nBits) or adjust nTime.`
— surfaced as an exit `2` `error:` message. Fix: raise `powLimit` (use a larger/easier
`nBits`) or change `nTime`.

### `validate` reports problems

Each diagnostic is `SEVERITY code: message`, where `code` is the exact field path (e.g.
`networks.main.magicBytes`). Look the code up in
[`RECIPE-REFERENCE.md`](RECIPE-REFERENCE.md#validation-rules) for the rule and fix the field.

### `error: ...` with exit 2

A usage or input error: a required option missing, an unknown command, a recipe file that
doesn't exist, malformed JSON, or an unknown `algorithm`. The message after `error:`
identifies the cause.

---

## 8. Roadmap / not yet implemented

The foundry currently generates four coin types (Bitcoin/PoW, Dash/Masternode, PIVX/PoS,
Ravencoin/Token) and all are proven end-to-end in CI. Items below are **planned, not yet
implemented** — do not rely on them.

- **Multi-algorithm PoW for Bitcoin base:** only `sha256d` is managed-mined today. The
  catalogue registers `x11`, `quark`, and `x16r` as compile-mined stubs (validated, not
  generated via the Bitcoin generator). Planned: Scrypt, RandomX, Yespower, Ghostrider,
  CryptoNight, X11, NeoScrypt, Argon2d.
- **Qt GUI for Dash, PIVX, Ravencoin:** autotools builds disable the GUI (`--without-gui`).
  GUI builds for these bases are not tested.
- **Windows and macOS for Dash, PIVX, Ravencoin:** the Windows cross-compile and macOS
  native build are proven only for the Bitcoin/CMake base.
- **Lottery/bingo blocks** (`rewards.lottery`): parsed by the model, not implemented in any
  generator. See [`docs/design/configurable-knobs.md`](design/configurable-knobs.md).
- **Contract generators** ("Stage Z"): EVM/Solidity studio, service/legal-doc contracts,
  native-asset issuance, and Bitcoin-script (multisig/timelock/escrow/PSBT) modules.
