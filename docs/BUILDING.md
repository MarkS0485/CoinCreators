# Building a generated coin — Linux, Windows, macOS

`coincreators new` emits a complete Bitcoin Core v29.1 source tree with your coin's identity
patched in (`out/<coin>`). That tree builds with Bitcoin Core's normal CMake flow. This guide
gives the exact, verified commands for all three desktop platforms.

All builds disable the wallet and GUI for a lean daemon:

```
-DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
```

Targets: `bitcoind` (the daemon) and `bitcoin-cli` (needed for the genesis smoke check). The
binaries are **not** renamed for the MVP, so they keep the `bitcoin*` names.

> All three targets below were verified to compile from the same generated tree, and the Linux
> daemon was confirmed to start on regtest and serve its own mined genesis
> (`getbestblockhash == genesis.json .regtest.hash`). Because Windows and macOS compile the
> identical source, the chain identity is the same.

## Linux (native)

```bash
sudo apt-get install -y build-essential cmake pkgconf python3 libevent-dev libboost-dev
cmake -B out/moon/build -S out/moon \
  -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
cmake --build out/moon/build -j"$(nproc)" --target bitcoind bitcoin-cli
# -> out/moon/build/bin/bitcoind   (ELF 64-bit)
```

Smoke test:

```bash
B=out/moon/build/bin
"$B/bitcoind" -regtest -datadir="$PWD/rt" -daemon
"$B/bitcoin-cli" -regtest -datadir="$PWD/rt" getbestblockhash   # == genesis.json .regtest.hash
"$B/bitcoin-cli" -regtest -datadir="$PWD/rt" stop
```

## Windows (cross-compiled from Linux via Bitcoin `depends` + mingw-w64)

Native MSVC builds are possible, but the proven path is cross-compiling from Linux — the same
way Bitcoin Core ships its Windows release. Install the cross toolchain and build the
dependencies once, then point CMake at the generated `depends` toolchain file.

```bash
sudo apt-get install -y g++-mingw-w64-x86-64 mingw-w64-tools cmake make curl
sudo update-alternatives --set x86_64-w64-mingw32-g++ /usr/bin/x86_64-w64-mingw32-g++-posix

# Build the Windows dependencies (boost, libevent, ...). Slowest step; do it once.
make -C base-bitcoin/depends HOST=x86_64-w64-mingw32 NO_QT=1 -j"$(nproc)"

# Configure + build the generated coin with the depends toolchain.
cmake -B out/moon/build-win -S out/moon \
  --toolchain base-bitcoin/depends/x86_64-w64-mingw32/toolchain.cmake \
  -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
cmake --build out/moon/build-win -j"$(nproc)" --target bitcoind bitcoin-cli
# -> out/moon/build-win/bin/bitcoind.exe   (PE32+ executable, x86-64, MS Windows)
```

`depends` here is Bitcoin Core's own dependency builder in the base tree; the generated coin
tree is a copy of that base, so a single `depends` prefix can serve every coin you generate
from the same base version.

## macOS (native, on Apple hardware)

Cross-compiling Apple binaries from Linux requires the license-gated macOS SDK, so build
natively on macOS (a developer's Mac, or a `macos-latest` CI runner — see `docs/CI.md`):

```bash
brew install cmake pkgconf boost libevent
cmake -B out/moon/build -S out/moon \
  -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF
cmake --build out/moon/build -j"$(sysctl -n hw.ncpu)" --target bitcoind bitcoin-cli
# -> out/moon/build/bin/bitcoind   (Mach-O 64-bit)
```

## Where the builds run in this project

- **Linux + Windows**: a provisioned Ubuntu build box (`_scripts/box-build-linux.sh`,
  `_scripts/box-build-windows.sh`) with `-j28`. The box never needs to run the Windows binary —
  cross-compilation produces the `.exe` and the genesis is validated by the Linux run of the
  same source.
- **macOS**: the `macos-build` job in `.github/workflows/ci.yml` on a `macos-latest` runner.
- **Linux (reproducible)**: the `coin-build` job in CI also builds and smoke-tests on Ubuntu.

A generated coin's genesis is identical across platforms because the mined constants live in
the source (`chainparams.cpp`), not in any per-OS configuration.
