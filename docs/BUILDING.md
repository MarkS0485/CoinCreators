# Building a generated coin  -  Linux, Windows, macOS

`forge new` emits a complete coin daemon source tree with the chain identity patched in.
The build system and toolchain requirements depend on the coin type. The four bases below are the
ones proven end-to-end in CI; the build system + toolchain for every base (all 22 generators) is
recorded in `templates/bases/manifest.json` (`buildSystem` / `buildMethod` / `buildDeps`). The
build path falls into a few patterns: CMake-native, autotools-native, and autotools in an
`ubuntu:20.04` container for old-toolchain bases.

| Type | Base | Build system | Toolchain |
|------|------|-------------|-----------|
| PoW | Bitcoin v29.1 | CMake | Modern gcc/clang; macOS native for GUI |
| Masternode | Dash v23.1.3 | Autotools | Modern gcc (ubuntu-latest) |
| PoS | PIVX v5.6.1 | Autotools | Old toolchain (gcc-9 / ubuntu:20.04) |
| Token | Ravencoin v4.6.1 | Autotools | Old toolchain (gcc-9 / ubuntu:20.04) |

For the full list of bases, their pinned tags and quirks, see [`coin-types.md`](coin-types.md). For
the CI jobs that build the four types above see [`CI.md`](CI.md).

---

## Bitcoin/PoW  -  CMake

### Linux (native)

```bash
sudo apt-get install -y build-essential cmake pkgconf python3 libevent-dev libboost-dev
cmake -B out/moon/build -S out/moon \
  -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
cmake --build out/moon/build -j"$(nproc)" --target bitcoind bitcoin-cli
# -> out/moon/build/bin/mooncoind   (ELF 64-bit, branded name)
```

Smoke test:

```bash
B=out/moon/build/bin
"$B/mooncoind" -regtest -datadir="$PWD/rt" -daemon -fallbackfee=0.0001
"$B/mooncoin-cli" -regtest -datadir="$PWD/rt" getbestblockhash   # == genesis.json .regtest.hash
"$B/mooncoin-cli" -regtest -datadir="$PWD/rt" stop
```

The binary names reflect the coin's branding (derived from `identity.name` or `branding.binaryName`).
CMake targets still use the original `bitcoind` / `bitcoin-cli` names.

### macOS (native)

```bash
brew install cmake pkgconf boost libevent qt@5 sqlite qrencode
cmake -B out/moon/build -S out/moon \
  -DBUILD_GUI=ON -DENABLE_WALLET=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF \
  -DCMAKE_PREFIX_PATH="$(brew --prefix qt@5)"
cmake --build out/moon/build -j"$(sysctl -n hw.ncpu)"
# -> out/moon/build/bin/mooncoind  (Mach-O 64-bit)
# -> out/moon/build/bin/mooncoin-qt  (Qt GUI, macOS only)
```

Cross-compiling Apple binaries from Linux requires the license-gated macOS SDK, so macOS builds
run natively (developer Mac or `macos-latest` CI runner).

### Windows (cross-compiled from Linux via Bitcoin `depends` + mingw-w64)

The proven path is cross-compiling from Linux  -  the same way Bitcoin Core ships its Windows
release. This is how `_scripts/box-build-windows.sh` works.

```bash
sudo apt-get install -y g++-mingw-w64-x86-64 mingw-w64-tools cmake make curl
sudo update-alternatives --set x86_64-w64-mingw32-g++ /usr/bin/x86_64-w64-mingw32-g++-posix

# Build the Windows dependencies (boost, libevent, ...). Slowest step; do it once per base version.
make -C base-bitcoin/depends HOST=x86_64-w64-mingw32 NO_QT=1 -j"$(nproc)"

# Configure + build the generated coin with the depends toolchain.
cmake -B out/moon/build-win -S out/moon \
  --toolchain base-bitcoin/depends/x86_64-w64-mingw32/toolchain.cmake \
  -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
cmake --build out/moon/build-win -j"$(nproc)" --target bitcoind bitcoin-cli
# -> out/moon/build-win/bin/mooncoind.exe   (PE32+, x86-64)
```

`depends` is Bitcoin Core's own dependency builder in the base tree. A single `depends` prefix
serves every coin generated from the same base version. The Windows binary is validated by
checking the Linux-built daemon against the same genesis hash  -  cross-compilation produces the
`.exe`; the Linux run proves the genesis is correct.

---

## Dash/Masternode  -  Autotools (Linux, modern gcc)

Dash v23.1.3 builds on a modern gcc; no container required.

```bash
sudo apt-get install -y build-essential libtool autotools-dev automake \
  pkg-config bsdmainutils libssl-dev libevent-dev libboost-all-dev libgmp-dev

cd out/moondash
./autogen.sh
./configure --without-gui --disable-wallet --disable-tests --disable-bench --disable-fuzz-binary
make -j"$(nproc)"
# -> src/mooncoin-masternoded   (branded daemon, ELF 64-bit)
```

Smoke test (genesis is mined by the daemon on first start):

```bash
cd out/moondash
DAEMON="$(ls src/*d | grep -vE 'test|bench' | head -1)"
rm -rf rt && mkdir rt
timeout 120 "$DAEMON" -regtest -datadir="$PWD/rt" -printtoconsole 2>&1 | tee regtest-console.log || true
# A fresh node accepting genesis logs: "UpdateTip: new best=... height=0"
grep -E 'UpdateTip: new best=.* height=0' regtest-console.log
```

Windows and macOS builds for Dash are not verified in CI. Native MSVC or depends cross-compile
may work but have not been tested.

---

## PIVX/PoS  -  Autotools (Linux, old toolchain)

PIVX v5.6.1 requires gcc-9, boost 1.71, and OpenSSL 1.1. Build inside an `ubuntu:20.04`
container (the approach used in CI and in `_scripts/box-moonstake.sh`).

**Using Docker:**

```bash
docker run --rm -v "$PWD/out/moonstake:/src" ubuntu:20.04 bash -lc '
  set -e
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -qq
  apt-get install -y -qq build-essential libtool autotools-dev automake pkg-config bsdmainutils \
    python3 libssl-dev libevent-dev libboost-all-dev libgmp-dev libsodium-dev libdb5.3++-dev \
    curl ca-certificates
  # PIVX builds librustzcash (Sapling) via cargo; install a pinned Rust toolchain.
  curl --proto "=https" --tlsv1.2 -sSf https://sh.rustup.rs | \
    sh -s -- -y --default-toolchain 1.69.0 --profile minimal
  export PATH="$HOME/.cargo/bin:$PATH"
  cd /src
  ./autogen.sh
  ./configure --without-gui --enable-wallet --with-incompatible-bdb --disable-tests --disable-bench
  make -j"$(nproc)"
'
# Daemon in out/moonstake/src/mooncoin-staked (or whatever your branding is)
```

**Sapling parameters (required at runtime):**

PIVX is Zcash-derived and refuses to start without the Sapling parameter files in
`~/.pivx-params` (or `~/<binaryName>-params` if the coin is rebranded). Copy them before
running the smoke test:

```bash
if ls out/moonstake/params/*.params >/dev/null 2>&1; then
  mkdir -p ~/.pivx-params
  cp out/moonstake/params/*.params ~/.pivx-params/
fi
```

For a production deployment, distribute the Sapling params with the coin and instruct users to
place them in the correct directory.

Windows and macOS builds for PIVX are not verified in CI.

---

## Ravencoin/Token  -  Autotools (Linux, old toolchain)

Ravencoin v4.6.1 also requires the old toolchain and must be built with `--without-miniupnpc`
to sidestep a configure failure.

**Using Docker** (mirrors `_scripts/box-pivx-raven-build.sh`):

```bash
docker run --rm -v "$PWD/out/moontoken:/src" ubuntu:20.04 bash -lc '
  set -e
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -qq
  apt-get install -y -qq build-essential libtool autotools-dev automake pkg-config bsdmainutils \
    python3 libssl-dev libevent-dev libboost-all-dev libgmp-dev libsodium-dev libdb5.3++-dev
  cd /src
  ./autogen.sh
  ./configure --without-gui --enable-wallet --with-incompatible-bdb --disable-tests --disable-bench \
    --without-miniupnpc
  make -j"$(nproc)"
'
# Daemon in out/moontoken/src/mooncoin-tokend
```

Smoke test is identical to the Dash/PIVX pattern  -  watch for
`UpdateTip: new best=... height=0` or `init message: Done loading` in the daemon output.

Windows and macOS builds for Ravencoin are not verified in CI.

---

## Box scripts (`_scripts/`)

The `_scripts/` directory contains the Ubuntu build-box scripts used for proving the generated
coins on a real machine. Key scripts:

| Script | What it does |
|--------|-------------|
| `box-build-linux.sh` | Bitcoin/PoW: CMake build, Linux daemon + smoke test |
| `box-build-windows.sh` | Bitcoin/PoW: CMake cross-compile to Windows `.exe` via depends + mingw |
| `box-dash-coin.sh` | Dash/Masternode: generate + autotools build + regtest smoke test |
| `box-moonstake.sh` | PIVX/PoS: generate + docker build + Sapling params + regtest smoke test |
| `box-moontoken.sh` | Ravencoin/Token: generate + docker build + regtest smoke test |
| `box-build-all-linux.sh` | All four coin types in sequence |
| `box-strip.sh` | Strip debug symbols from built binaries |

These scripts are the reference implementations that CI mirrors step-for-step.

---

## Where builds run in this project

| Platform | How | Notes |
|----------|-----|-------|
| Linux (Ubuntu) | CI `coin-build` job + box scripts | All four types proven here |
| Linux (Ubuntu 20.04 container) | CI `pivx-build` / `raven-build` jobs | Required for old-toolchain bases |
| macOS | CI `macos-build` job (native, `macos-latest`) | Bitcoin/PoW only; builds with GUI |
| Windows | `box-build-windows.sh` (cross-compile from Linux) | Bitcoin/PoW only |

A generated coin's genesis constants live in `chainparams.cpp`, not in any per-OS configuration,
so the chain identity is identical across all platforms that build the same source tree.
