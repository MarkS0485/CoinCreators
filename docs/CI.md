# CI — how CoinCreators is built and the compile is offloaded

The whole point of CI here is that **a laptop should never compile a C++ coin daemon**. The
.NET foundry runs anywhere; GitHub Actions (Ubuntu) does the heavy C++ compile.

`.github/workflows/ci.yml` has three jobs: `dotnet` (build + test the foundry), `coin-build`
(generate + compile the daemon on Ubuntu), and `macos-build` (the same, natively on macOS). For
the full cross-platform build guide — including the Windows cross-compile on the build box — see
[`BUILDING.md`](BUILDING.md).

## `dotnet` — build + test the foundry
Builds `CoinCreators.slnx` under the strict ruleset (`TreatWarningsAsErrors`, analyzers at
`latest-all`, checked arithmetic) and runs the test suite. The genesis golden-vector tests prove
the serialization reproduces Bitcoin's real mainnet/testnet/regtest genesis hashes byte-for-byte.

The `Category=Slow` test (a managed mine of Bitcoin's *mainnet-difficulty* genesis from nonce 0,
~2 billion hashes) is excluded in CI — the `coin-build` job is a stronger proof and the slow mine
would add ~15 minutes single-threaded. Run it locally with
`dotnet test --filter "Category=Slow"` if you want it.

## `coin-build` — generate a coin and compile the real daemon
1. Installs Bitcoin v29.1's build deps (no wallet, no GUI):
   `build-essential cmake pkgconf python3 libevent-dev libboost-dev jq`.
2. Shallow-clones Bitcoin Core at the pinned tag `v29.1`
   (commit `fd784f277427aea7b25a8cdcd328b18a9fa64c0d`, recorded in `templates/bases/manifest.json`).
   We clone at CI time rather than vendoring a submodule — Bitcoin's history is multi-GB and would
   bloat both the repo and the laptop. The clone is the generator's `--base` input.
3. Runs the foundry:
   `dotnet run --project src/CoinCreators.Cli -- new --recipe samples/mvp-moon.json --base base-bitcoin --out out/moon`.
4. Configures + builds just the daemon:
   ```
   cmake -B out/moon/build -S out/moon -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
   cmake --build out/moon/build -j"$(nproc)" --target bitcoind
   ```
5. **Smoke test:** starts `bitcoind -regtest`, waits for RPC, and asserts `getbestblockhash`
   equals the regtest genesis hash in `out/moon/genesis.json`. A fresh node's best block *is* its
   genesis, so this proves the compiled daemon accepts the genesis the foundry mined — the
   end-to-end correctness guarantee.
6. Uploads `COIN.md`, `genesis.json` and the build log as the `moon-coin` artifact.

Both `bitcoind` and `bitcoin-cli` are built (the smoke test needs the CLI).

## `macos-build` — native macOS build
Identical to `coin-build` but on a `macos-latest` runner with Homebrew deps
(`cmake pkgconf boost libevent`). Cross-compiling Apple binaries would need the license-gated
macOS SDK, so the Mac build runs natively on Apple hardware. Same generate → CMake build →
regtest genesis smoke test.

## Reproducing the compile locally (WSL2 / Docker)
You don't need this for development, only if you want to build a generated coin yourself:

```bash
# from a generated tree (out/moon):
sudo apt-get install -y build-essential cmake pkgconf python3 libevent-dev libboost-dev
cmake -B out/moon/build -S out/moon -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
cmake --build out/moon/build -j"$(nproc)" --target bitcoind
out/moon/build/bin/bitcoind -regtest -datadir=/tmp/rt -daemon
out/moon/build/bin/bitcoin-cli -regtest -datadir=/tmp/rt getblockchaininfo
```

Windows is the *generation* host; Linux/Docker is the *compile* host.
