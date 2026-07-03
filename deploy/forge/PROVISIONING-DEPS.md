# Forge build-box provisioning deps  -  tracker

Running record of every package/tool the coin builds need, so `deploy/server-setup.sh` (host +
autotools image) and `deploy/templates/build-box.cloud-init.yaml` stay the source of truth. When a
base fails for a missing lib/tool, add it here AND to the relevant script, then rebuild.

## Host toolchain (cmake bases build natively via the `depends` system)
In `server-setup.sh` -> `install_host_toolchain`:
- base: build-essential g++ make pkg-config cmake autoconf automake libtool bsdmainutils python3
  python3-setuptools zip unzip xz-utils bzip2 ca-certificates curl wget git
- mingw: g++-mingw-w64-x86-64 binutils-mingw-w64-x86-64 (POSIX threading alternative)
- **Linux Qt GUI depends build** (added  -  without these only the Windows wallet builds):
  - `ninja-build`  -  native_protobuf / libmultiprocess sub-packages build with cmake+Ninja
  - `bison` (yacc)  -  libxkbcommon
  - `xutils-dev`  -  xorg-macros for the xcb libs
  - `flex`, `gperf`  -  fontconfig / misc
  - **imp shim** (`server-setup.sh` -> `install_imp_shim`): Python 3.12 removed stdlib `imp`, but automake's
    `py-compile` inside xcb_proto 1.14.1 (a Qt depends sub-package) still `import imp`s -> the WHOLE Linux Qt
    depends build dies "No module named 'imp'". Shim written to the python3 stdlib dir; purely additive.
    Deployed live to both agents 2026-06-13; baked into server-setup.sh for future boxes.

## Autotools image `coin-build:focal2` (alias `coin-build:focal`)  -  old forks (Ubuntu 20.04)
In `server-setup.sh` -> `build_autotools_image` Dockerfile:
- base: build-essential g++ make cmake pkg-config autoconf automake libtool bsdmainutils python3
  zip unzip xz-utils bzip2; libboost-all-dev libevent-dev libssl-dev libfmt-dev libdb++-dev
  libsqlite3-dev libminiupnpc-dev libnatpmp-dev libzmq3-dev; mingw posix
- **added** (forks that failed): `libgmp-dev` (Syscoin: "libgmp headers missing"),
  `libsodium-dev`, `libqrencode-dev`, `libcurl4-openssl-dev`, `ninja-build`, `bison`, `flex`, `gperf`
- **added 2026-06-13** (rebuild image to apply: `server-setup.sh --image-only --rebuild-image`):
  `libb2-dev` (BitcoinGold: "blake2b_init_param in -lb2... no / BLAKE2 crypto library not found"),
  `xutils-dev` (Dash: "Package xorg-macros was not found in the pkg-config search path")

## Per-base build-hook fixes (`deploy/forge/build-hook.sh`)
- autotools wallet: `--with-incompatible-bdb` (image ships BDB 5.3, forks want 4.8)
- coin_name discovery looks only in build output dirs (README.md ended in "d")
- shared `depends` cache (SOURCES_PATH/BASE_CACHE) so Qt builds once

## build-hook autotools fixes (2026-06-13)
- **Package naming**: name is now derived from the actual built daemon INSIDE the container AFTER the compile
  (was calling coin_name() before src/*d existed -> every autotools pkg fell back to "coin-<dir>").
- **`mkdir -p m4`** before autogen in both lanes  -  fixes "aclocal: couldn't open directory 'm4'" on forks
  that reference m4/ in configure.ac without committing the dir.

## Autotools -> WINDOWS (mingw) long tail  -  per-base SOURCE issues, NOT a single image/dep fix
The Windows cross-build of the OLD forks fails for reasons internal to each fork's source / depends, e.g.:
- `alloca.h: No such file or directory`  -  fork includes alloca.h (POSIX) which mingw lacks; needs a source shim.
- `configure: error: The BLAKE2 crypto library not found`  -  fork wants libb2 for the mingw triplet (depends).
- `configure: error: libgmp headers missing`  -  GMP for the MINGW triplet (host libgmp-dev does NOT satisfy this).
- `configure: error: libdb_cxx headers missing`  -  the mingw depends BDB isn't being picked up by config.site.
These are per-fork porting tasks. cmake bases get the full Qt GUI on BOTH platforms via depends and are the
reliable path; the autotools forks reliably produce the LINUX daemon (wallet, no GUI) and Windows is best-effort.

## Findings from the 2026-06-13 farm run (for the user to weigh up)
- **BitcoinGold** (autotools): `configure: error: The BLAKE2 crypto library not found` -> added `libb2-dev`
  to the focal Dockerfile (rebuild the image to apply: `server-setup.sh --rebuild-image`).
- **Particl** (autotools): `configure: error: a compiler with C++20 support is required`  -  the focal image
  is Ubuntu 20.04/gcc-9, too old for C++20. Needs a NEWER autotools base image (e.g. Ubuntu 22.04/gcc-11+)
  for the C++20 forks; not a hook fix.
- **eCash** (cmake): imp shim got it PAST xcb_proto, but its pinned old `libxkbcommon` then fails on
  `-Werror=array-bounds` under the host's modern gcc. Per-base (its depends version); would need a
  `-Wno-error`/package bump scoped to that depends. Left for the user.
- **Komodo** `libdb_cxx headers missing`, **Pivx**/**Peercoin** depends/exit-2  -  per-base, left for the user.

## TOOLCHAIN ERA: one image cannot serve all 22 bases
The bases span ~6 years of Bitcoin toolchain. A single `coin-build:focal` (Ubuntu 20.04: gcc-9 host [now
g++-10 added], mingw-w64 **gcc-9**, boost 1.71, OpenSSL 1.1, BDB 5.3) is the middle ground, but the edges
break:
- **Particl** (modern, C++20): Linux needs g++-10 (added to the image), but its WINDOWS build fails
  `x86_64-w64-mingw32-g++-posix: unrecognized option '-std=c++20'; did you mean '-std=c++2a'?`  -  the
  20.04 mingw is gcc-9 (c++2a only). Needs a NEWER mingw (Ubuntu 22.04 -> mingw gcc-10, or 24.04 -> gcc-13).
- **Pivx** (old, boost 1.71 / Qt 5.9.7): needs an OLDER gcc-7 (Ubuntu 18.04) to build that vintage depends.
The provisioning should grow per-era images (`coin-build:bionic` 18.04, `coin-build:focal` 20.04,
`coin-build:jammy` 22.04) and the build-hook should pick the image per base (or try-fallback). Today only
focal exists, so the C++20-Windows and the very-old bases are the known gaps.

## Bespoke build-system bases (NOT generic Bitcoin autotools  -  need their own path)
- **Komodo**  -  a Zcash/Komodo derivative built via `zcutil/build.sh`, which runs its OWN depends system
  (builds BDB 4.8, boost, libsodium, and the Rust/zcash crypto from source). The generic
  `./autogen.sh && ./configure` path can't satisfy it (its configure expects the depends-built BDB, not a
  system one), so "libdb_cxx headers missing" persists regardless of image BDB. Real fix: a per-base hook
  path that runs `./zcutil/build.sh -j$(nproc)` (heavy: needs rust + full depends, ~30-60min). Daemon-only
  (no Qt GUI).
- **Pivx**  -  old depends pins (boost 1.71 Linux, Qt 5.9.7 mingw `numeric_limits`) fail on modern host gcc;
  needs an Ubuntu-18/bionic container (gcc-7) to build that vintage depends. Awaiting build-method confirmation.

## BDB 4.8 build notes (image, for genuine autotools forks that want 4.8)
- `db-4.8.30.NC` to /opt/db4.8 + /usr/include/db4.8 (so Bitcoin's BITCOIN_FIND_BDB48 macro's `<db4.8/db_cxx.h>`
  search auto-finds it  -  plain CPPFLAGS does NOT reach that macro reliably).
- Patches: `atomic.h` (__atomic_compare_exchange rename), **`pthread_yield`->`sched_yield`** (removed in
  glibc 2.31 / Ubuntu 20.04  -  else link fails "undefined reference to pthread_yield"), `chmod u+rwx dist/`.

## Still-open per-base issues (under investigation)
- Dash (cmake): "CMake unable to find Unix Makefiles / CMAKE_C_COMPILER not set"  -  depends toolchain
- BitcoinGold (equihash): build hook exits 7 (no packages)  -  neither linux nor windows produced; needs a look.
