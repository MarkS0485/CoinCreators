# CoinCreators

A from-scratch cryptocurrency **coin foundry**. Given a recipe, it generates a complete,
buildable coin daemon source tree — forking a base chain, setting consensus parameters,
**mining a fresh genesis block**, and rewriting the chain identity (magic bytes, ports, address
prefixes, bech32 HRP) so the daemon builds and accepts its own genesis.

It is the *inversion* of a wallet/exchange platform: where those **consume** running coin
daemons over RPC, CoinCreators **produces** the coins. It is fully standalone — no dependency on
any external crypto library.

## Status (MVP)

The vertical slice is working end-to-end: **Bitcoin v29.1 base, SHA-256d, Proof of Work.**

- `CoinCreators.Genesis` builds and mines genesis byte-for-byte like Bitcoin Core. Proven by
  golden-vector tests that reproduce Bitcoin's real mainnet/testnet/regtest genesis hashes.
- `CoinCreators.Generators.Pow` patches `chainparams.cpp` / `chainparamsbase.cpp` for the three
  classic networks (main / testnet3 / regtest), re-mining genesis for each.
- `coincreators new --recipe r.json --base <bitcoin-tree> --out <dir>` emits a buildable tree.
- CI (GitHub Actions) compiles the generated daemon on Ubuntu and asserts it accepts its mined
  genesis — so no local C++ toolchain is needed. See `docs/CI.md`.

Planned next (per `PLAN.md`): multi-algorithm support incl. **CPU-only** (RandomX, Yespower,
Ghostrider, CryptoNight), then PoS (PIVX), Masternode (Dash), token (Ravencoin/Elements), and the
contract generators (EVM / service / native-asset / script).

## Layout

```
src/CoinCreators.Algorithms   PoW algorithm abstraction + SHA-256d
src/CoinCreators.Genesis      byte-exact genesis construction + miner  (proven)
src/CoinCreators.Core         CoinSpec recipe model, validation, generator pipeline
src/CoinCreators.Templates    region-scoped patch-set engine + powLimit formatter
src/CoinCreators.Generators.Pow   Bitcoin SHA-256d clone generator
src/CoinCreators.Cli          the `coincreators` command-line tool
templates/bases               base-chain manifest + pinned reference files
samples/mvp-moon.json         the canonical MVP recipe
```

## Quick start

```bash
dotnet test CoinCreators.slnx --filter "Category!=Slow"   # fast suite
coincreators validate --recipe samples/mvp-moon.json
coincreators new --recipe samples/mvp-moon.json --base <bitcoin-source-tree> --out out/moon
```

Compiling the generated coin is a Linux/Docker job (Bitcoin Core builds with CMake) — see
`docs/CI.md`. `CONTRACT.md` documents the recipe schema and CLI contract.

For the full user guide and recipe reference, see
[`docs/USING-COINCREATORS.md`](docs/USING-COINCREATORS.md) and
[`docs/RECIPE-REFERENCE.md`](docs/RECIPE-REFERENCE.md).
