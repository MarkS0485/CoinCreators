# Forge

A from-scratch cryptocurrency **coin foundry**. Given a JSON recipe, it generates a complete,
buildable coin daemon source tree — forking a base chain, rewriting the chain identity (magic
bytes, ports, address prefixes, bech32 HRP, the genesis message), optionally patching
economics/difficulty/checkpointing parameters, and either mining a fresh genesis block outright
(Bitcoin/SHA-256d) or injecting a self-mining loop so the daemon mines its own genesis on the
build box (Dash/X11, PIVX/Quark, Ravencoin/X16R).

It is the *inversion* of a wallet or exchange platform: where those **consume** running coin
daemons over RPC, Forge **produces** the coins. It is fully standalone — no dependency
on any external crypto library.

## Supported coin types

Forge has **22 generators** across four families. The four bases below are the reference bases
proven end-to-end in CI; the full list (all 22, with pinned tags and quirks) is in
[`docs/coin-types.md`](docs/coin-types.md).

| Family | Reference base | Version | Algorithm | Genesis |
|------|------|---------|-----------|---------|
| **PoW** (16 generators) | Bitcoin | v29.1 | sha256d | Mined in managed code (C#) |
| **Masternode** (2) | Dash | v23.1.3 | x11 | Mined by the daemon on first start |
| **PoS** (3) | PIVX | v5.6.1 | quark | Mined by the daemon on first start |
| **Token/Asset** (1) | Ravencoin | v4.6.1 | x16r | Mined by the daemon on first start |

Only SHA-256d genesis is mined in managed C#; every other algorithm is mined by the generated
daemon on first start (compile-and-mine). See
[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md#managed-mined-vs-daemon-mined-genesis).

## Quick start

```bash
# Validate a recipe (no C++ toolchain required)
forge validate --recipe samples/mvp-moon.json

# Generate a PoW coin (Bitcoin base)
git clone --depth 1 --branch v29.1 https://github.com/bitcoin/bitcoin base-bitcoin
forge new --recipe samples/mvp-moon.json --base base-bitcoin --out out/moon

# Generate a Masternode coin (Dash base)
git clone --depth 1 --branch v23.1.3 https://github.com/dashpay/dash base-dash
forge new --recipe samples/mvp-moondash.json --base base-dash --out out/moondash

# Generate a PoS coin (PIVX base)
git clone --depth 1 --branch v5.6.1 https://github.com/PIVX-Project/PIVX base-pivx
forge new --recipe samples/mvp-moonstake.json --base base-pivx --out out/moonstake

# Generate a Token/Asset coin (Ravencoin base)
git clone --depth 1 --branch v4.6.1 https://github.com/RavenProject/Ravencoin base-raven
forge new --recipe samples/mvp-moontoken.json --base base-raven --out out/moontoken
```

Build the .NET solution and run the fast test suite:

```bash
dotnet build Forge.slnx
dotnet test Forge.slnx --filter "Category!=Slow"
```

Compiling a generated C++ daemon is a Linux/Docker job — see [`docs/building.md`](docs/building.md)
and [`docs/CI.md`](docs/CI.md). The Bitcoin-base daemon is also built natively on macOS in CI.

## CLI command summary

| Command | Synopsis |
|---------|---------|
| `new` | `forge new --recipe <f> --base <dir> --out <dir> [--patchset <f>]` — generate a coin source tree |
| `update` | `forge update --recipe <f> --base <new-upstream> --out <dir> [--prev-base <dir>] [--patchset <f>]` — re-derive against a newer upstream |
| `patchset` | `forge patchset --base <upstream> --coin <generated> --out <f>` — unified diff between two trees |
| `apply` | `forge apply --patch <f> --onto <upstream>` — apply a unified patch by context |
| `validate` | `forge validate --recipe <f>` — check a recipe without generating |
| `algos` | `forge algos` — list registered PoW algorithms |
| `address-prefix` | `forge address-prefix <char>` — solve the base58 version byte for a desired leading character |

For full details see [`docs/cli.md`](docs/cli.md).

## Documentation

Start with the [documentation index](docs/README.md). Key pages:

| Document | Contents |
|----------|---------|
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | End-to-end pipeline, managed-vs-daemon genesis, project responsibilities |
| [`docs/cli.md`](docs/cli.md) | All 7 CLI commands with options, examples, and exit codes |
| [`docs/RECIPE-REFERENCE.md`](docs/RECIPE-REFERENCE.md) | Complete `coincreators-recipe/v1` schema — every field, knob→C++ map, per-base matrix, validation rules |
| [`docs/coin-types.md`](docs/coin-types.md) | All 22 generators: base, algorithm, genesis approach, quirks |
| [`docs/COMMAND-CHANNEL.md`](docs/COMMAND-CHANNEL.md) | The `forge-agent` WSS protocol: envelope, frames, job verbs, lifecycle |
| [`docs/AGENT.md`](docs/AGENT.md) | Running `forge-agent`: env vars, hook contract, security posture |
| [`docs/API-REFERENCE.md`](docs/API-REFERENCE.md) | Public library API (Core / Genesis / Algorithms / Protocol) |
| [`docs/BUILDING.md`](docs/BUILDING.md) | Cross-platform build guide: Linux, Windows (cross-compile), macOS, box scripts |
| [`docs/CI.md`](docs/CI.md) | The six-job CI pipeline: foundry tests + C++ compile for the four reference coin types |
| [`docs/design/configurable-knobs.md`](docs/design/configurable-knobs.md) | Design notes: knob capability matrix, Tier 1 vs Tier 2 |

## Layout

```
src/Forge.Algorithms             PoW algorithm abstraction + SHA-256d
src/Forge.Genesis                byte-exact genesis construction + miner
src/Forge.Core                   CoinSpec recipe model, validation, generator pipeline, algorithm catalogue
src/Forge.Templates              region-scoped patch-set engine + powLimit formatter
src/Forge.Generators.Common      shared generator helpers (GenesisH0, Makefile/seed rebranding)
src/Forge.Generators.Pow         16 PoW generators (Bitcoin, Litecoin, …)
src/Forge.Generators.Masternode  2 Masternode generators (Dash, Syscoin)
src/Forge.Generators.Pos         3 Proof-of-Stake generators (PIVX, Particl, Peercoin)
src/Forge.Generators.Token       1 asset/token generator (Ravencoin)
src/Forge.Patches                unified-diff machinery (patchset / apply)
src/Forge.Update                 CoinUpdater — re-derive against a newer upstream
src/Forge.Protocol               WSS command-channel wire types (envelope, frames, replay guard)
src/Forge.Agent                  the `forge-agent` build agent (dials out over WSS)
src/Forge.Cli                    the `forge` command-line tool
templates/bases                  base-chain manifest + pinned reference files
samples/                         one MVP recipe per base (mvp-*.json) + seeded-moon.json
recipes/                         knob-by-knob recipe variants across all four families
_scripts/                        build-box shell scripts (Linux, Windows cross-compile)
```
