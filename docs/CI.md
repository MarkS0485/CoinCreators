# CI  -  how Forge is built and the compile is offloaded

The whole point of CI here is that **a laptop should never compile a C++ coin daemon**. The
.NET foundry runs anywhere; GitHub Actions (Ubuntu) does the heavy C++ compile.

`.github/workflows/ci.yml` has six jobs. The Bitcoin-base (CMake) lane: `dotnet` (build + test
the foundry), `coin-build` (generate + compile the daemon on Ubuntu), and `macos-build` (the same,
natively on macOS). The new-coin-type (autotools) lane: `dash-build`, `pivx-build`, `raven-build`
(below). These four bases (Bitcoin, Dash, PIVX, Ravencoin) are the `status: current` bases; the
other 18 generators are proven on the build box (see `templates/bases/manifest.json` and
[`coin-types.md`](coin-types.md)). For the full cross-platform build guide  -  including the Windows
cross-compile on the build box  -  see [`BUILDING.md`](BUILDING.md).

## `dotnet`  -  build + test the foundry
Builds `CoinCreators.slnx` under the strict ruleset (`TreatWarningsAsErrors`, analyzers at
`latest-all`, checked arithmetic) and runs the test suite. The genesis golden-vector tests prove
the serialization reproduces Bitcoin's real mainnet/testnet/regtest genesis hashes byte-for-byte.

The `Category=Slow` test (a managed mine of Bitcoin's *mainnet-difficulty* genesis from nonce 0,
~2 billion hashes) is excluded in CI  -  the `coin-build` job is a stronger proof and the slow mine
would add ~15 minutes single-threaded. Run it locally with
`dotnet test --filter "Category=Slow"` if you want it.

## `coin-build`  -  generate a coin and compile the real daemon
1. Installs Bitcoin v29.1's build deps (no wallet, no GUI):
   `build-essential cmake pkgconf python3 libevent-dev libboost-dev jq`.
2. Shallow-clones Bitcoin Core at the pinned tag `v29.1`
   (commit `fd784f277427aea7b25a8cdcd328b18a9fa64c0d`, recorded in `templates/bases/manifest.json`).
   We clone at CI time rather than vendoring a submodule  -  Bitcoin's history is multi-GB and would
   bloat both the repo and the laptop. The clone is the generator's `--base` input.
3. Runs the foundry:
   `dotnet run --project src/Forge.Cli -- new --recipe samples/mvp-moon.json --base base-bitcoin --out out/moon`.
4. Configures + builds just the daemon:
   ```
   cmake -B out/moon/build -S out/moon -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
   cmake --build out/moon/build -j"$(nproc)" --target bitcoind
   ```
5. **Smoke test:** starts `bitcoind -regtest`, waits for RPC, and asserts `getbestblockhash`
   equals the regtest genesis hash in `out/moon/genesis.json`. A fresh node's best block *is* its
   genesis, so this proves the compiled daemon accepts the genesis the foundry mined  -  the
   end-to-end correctness guarantee.
6. Uploads `COIN.md`, `genesis.json` and the build log as the `moon-coin` artifact.

Both `bitcoind` and `bitcoin-cli` are built (the smoke test needs the CLI).

## `macos-build`  -  native macOS build
Identical to `coin-build` but on a `macos-latest` runner with Homebrew deps
(`cmake pkgconf boost libevent`). Cross-compiling Apple binaries would need the license-gated
macOS SDK, so the Mac build runs natively on Apple hardware. Same generate -> CMake build ->
regtest genesis smoke test.

## The new coin types  -  `dash-build`, `pivx-build`, `raven-build`
These three bases (Dash, PIVX, Ravencoin) are **autotools** forks, not CMake, and their genesis is
**mined by the daemon at runtime** (compile-and-mine). There is therefore *no* precomputed genesis
hash to diff against  -  instead each smoke test asserts the freshly-built daemon comes up and
accepts a height-0 best block (`UpdateTip: new best=... height=0`, or failing an early-block log,
`init message: Done loading`). All three mirror the proven box scripts
(`_scripts/box-dash-coin.sh`, `_scripts/box-moonstake.sh`) step-for-step.

| Job | Runner | Build env | configure flags |
|---|---|---|---|
| `dash-build` | ubuntu-latest (native) | Dash v23 builds on modern gcc | `--without-gui --disable-wallet --disable-tests --disable-bench --disable-fuzz-binary` |
| `pivx-build` | ubuntu-latest -> `ubuntu:20.04` container | old toolchain (gcc-9, boost 1.71, openssl 1.1) | `--without-gui --enable-wallet --with-incompatible-bdb --disable-tests --disable-bench` |
| `raven-build` | ubuntu-latest -> `ubuntu:20.04` container | old toolchain | as PIVX, plus `--without-miniupnpc` |

PIVX keeps the **wallet enabled** because its masternode RPC references the wallet, so
`--disable-wallet` fails to link; `--with-incompatible-bdb` lets it use the modern system BDB.
Ravencoin's asset-layer RPC keeps the wallet on too, and `--without-miniupnpc` sidesteps a
configure failure. Each job clones the pinned tag (`v23.1.3` / `v5.6.1` / `v4.6.1`), generates the
coin with the host dotnet, builds inside the container (or natively for Dash), runs the regtest
smoke test, and uploads `COIN.md` + `genesis-mining.json` + a `regtest-console.log` snippet as an
`if: always()` artifact.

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
