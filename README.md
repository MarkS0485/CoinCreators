# CoinCreators

A from-scratch cryptocurrency **coin foundry**. Given a JSON recipe, it generates a complete,
buildable coin daemon source tree — forking a base chain, rewriting the chain identity (magic
bytes, ports, address prefixes, bech32 HRP, the genesis message), optionally patching
economics/difficulty/checkpointing parameters, and either mining a fresh genesis block outright
(Bitcoin/SHA-256d) or injecting a self-mining loop so the daemon mines its own genesis on the
build box (Dash/X11, PIVX/Quark, Ravencoin/X16R).

It is the *inversion* of a wallet or exchange platform: where those **consume** running coin
daemons over RPC, CoinCreators **produces** the coins. It is fully standalone — no dependency
on any external crypto library.

## Supported coin types

| Type | Base | Version | Algorithm | Genesis |
|------|------|---------|-----------|---------|
| **PoW** | Bitcoin | v29.1 | sha256d | Mined in managed code (C#) |
| **Masternode** | Dash | v23.1.3 | x11 | Mined by the daemon on first start |
| **PoS** | PIVX | v5.6.1 | quark | Mined by the daemon on first start |
| **Token/Asset** | Ravencoin | v4.6.1 | x16r | Mined by the daemon on first start |

## Quick start

```bash
# Validate a recipe (no C++ toolchain required)
coincreators validate --recipe samples/mvp-moon.json

# Generate a PoW coin (Bitcoin base)
git clone --depth 1 --branch v29.1 https://github.com/bitcoin/bitcoin base-bitcoin
coincreators new --recipe samples/mvp-moon.json --base base-bitcoin --out out/moon

# Generate a Masternode coin (Dash base)
git clone --depth 1 --branch v23.1.3 https://github.com/dashpay/dash base-dash
coincreators new --recipe samples/mvp-moondash.json --base base-dash --out out/moondash

# Generate a PoS coin (PIVX base)
git clone --depth 1 --branch v5.6.1 https://github.com/PIVX-Project/PIVX base-pivx
coincreators new --recipe samples/mvp-moonstake.json --base base-pivx --out out/moonstake

# Generate a Token/Asset coin (Ravencoin base)
git clone --depth 1 --branch v4.6.1 https://github.com/RavenProject/Ravencoin base-raven
coincreators new --recipe samples/mvp-moontoken.json --base base-raven --out out/moontoken
```

Build the .NET solution and run the fast test suite:

```bash
dotnet build CoinCreators.slnx
dotnet test CoinCreators.slnx --filter "Category!=Slow"
```

Compiling a generated C++ daemon is a Linux/Docker job — see [`docs/building.md`](docs/building.md)
and [`docs/CI.md`](docs/CI.md). The Bitcoin-base daemon is also built natively on macOS in CI.

## CLI command summary

| Command | Synopsis |
|---------|---------|
| `new` | `coincreators new --recipe <f> --base <dir> --out <dir>` — generate a coin source tree |
| `validate` | `coincreators validate --recipe <f>` — check a recipe without generating |
| `algos` | `coincreators algos` — list registered PoW algorithms |
| `address-prefix` | `coincreators address-prefix <char>` — solve the base58 version byte for a desired leading character |

For full details see [`docs/cli.md`](docs/cli.md).

## Documentation

| Document | Contents |
|----------|---------|
| [`docs/cli.md`](docs/cli.md) | Every CLI command with options, examples, and exit codes |
| [`docs/recipe-reference.md`](docs/recipe-reference.md) | Complete `coincreators-recipe/v1` schema — every field, type, constraints, and validation rules |
| [`docs/coin-types.md`](docs/coin-types.md) | One section per coin type: base, algorithm, genesis approach, binary names, per-type notes |
| [`docs/building.md`](docs/building.md) | Cross-platform build guide: Linux, Windows (cross-compile), macOS, box scripts, CI |
| [`docs/CI.md`](docs/CI.md) | The six-job CI pipeline: foundry tests + C++ compile for all four coin types |
| [`docs/design/configurable-knobs.md`](docs/design/configurable-knobs.md) | Design notes: knob capability matrix, Tier 1 vs Tier 2, recipe schema additions |

## Layout

```
src/CoinCreators.Algorithms             PoW algorithm abstraction + SHA-256d
src/CoinCreators.Genesis                byte-exact genesis construction + miner
src/CoinCreators.Core                   CoinSpec recipe model, validation, generator pipeline
src/CoinCreators.Templates              region-scoped patch-set engine + powLimit formatter
src/CoinCreators.Generators.Pow         Bitcoin v29.1 SHA-256d clone generator
src/CoinCreators.Generators.Masternode  Dash v23.1.3 Masternode (X11) generator
src/CoinCreators.Generators.Pos         PIVX v5.6.1 Proof-of-Stake (Quark) generator
src/CoinCreators.Generators.Token       Ravencoin v4.6.1 asset/token (X16R) generator
src/CoinCreators.Cli                    the `coincreators` command-line tool
templates/bases                         base-chain manifest + pinned reference files
samples/mvp-moon.json                   Bitcoin/PoW sample recipe (MoonCoin)
samples/mvp-moondash.json               Dash/Masternode sample recipe (MoonCoin Masternode)
samples/mvp-moonstake.json              PIVX/PoS sample recipe (MoonCoin Stake)
samples/mvp-moontoken.json              Ravencoin/Token sample recipe (MoonCoin Token)
_scripts/                               build-box shell scripts (Linux, Windows cross-compile)
```
