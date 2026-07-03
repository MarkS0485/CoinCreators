#!/usr/bin/env bash
# Forge agent FORGE_BUILD_HOOK  -  compile a generated coin source tree into Windows + Linux
# GUI wallet packages (Qt GUI + wallet ON), self-contained via the Bitcoin `depends` system so
# no host Qt/lib versions are needed. Mirrors the portal WalletCompiler recipes.
#
# Invoked by the agent as:  build-hook.sh <srcDir> <algorithm>
#   $1 = generated coin source dir (contains CMakeLists.txt or autogen.sh + depends/, or zcutil/ for Komodo)
#   $2 = algorithm (informational)
# Produces packages under <srcDir>/_artifacts/ :  <coin>-linux-x64.tar.gz, <coin>-windows-x64.zip
# Exit 0 if at least one package was produced; non-zero otherwise.
#
# PER-WALLET handling (from the 2026-06-13 full-log analysis  -  see FIX_LIST.md):
#  - Komodo (Zcash fork) -> ./zcutil/build.sh (its own depends), NOT generic autotools (else "libdb_cxx missing").
#  - Particl (C++20)      -> CXX=g++-10 in the autotools image (focal default g++-9 fails the C++20 probe).
#  - Verge (genbuild.sh)  -> git-init the staged tree so `git describe` doesn't fatal ("not a git repository").
#  - eCash/Pivx (cmake)   -> wallet-only fallback when the Qt depends/GUI build fails (still ship the daemon).
#  - BitcoinGold/Syscoin/Vertcoin -> fixed by image deps (libb2-dev, libgmp-dev) in server-setup.sh.
#  - cross-build contamination -> no shared BASE_CACHE (cmake bakes absolute build-NNN paths into configs).
set -uo pipefail
SRC="${1:?srcDir required}"; ALGO="${2:-}"
cd "$SRC" || { echo "[build-hook] srcDir '$SRC' missing" >&2; exit 2; }

# Restore the exec bit on build scripts across the WHOLE tree (incl. nested autotools sub-projects like
# Komodo's src/cryptoconditions, src/univalue, src/secp256k1, the depends/ helpers, and zcutil/). Generated/
# cloned trees frequently land these as 0644, and a non-executable autogen.sh / ltmain.sh / config.guess /
# zcutil/build.sh breaks the build mid-way ("Permission denied"). Cheap and idempotent; runs before any path.
find "$SRC" -type f \( -name '*.sh' -o -name 'configure' -o -name 'autogen.sh' -o -name 'config.guess' \
  -o -name 'config.sub' -o -name 'config.rpath' -o -name 'install-sh' -o -name 'missing' -o -name 'depcomp' \
  -o -name 'compile' -o -name 'test-driver' -o -name 'ltmain.sh' -o -name 'mkinstalldirs' \) \
  -exec chmod u+rwx {} + 2>/dev/null || true

# Bound parallelism per lane: the box runs up to 3 build slots, so cap -j so 3 concurrent
# compiles don't oversubscribe (28 cores / 3 ~= 9).
CORES=$(nproc 2>/dev/null || echo 4)
JOBS=$(( CORES / 3 )); [ "$JOBS" -lt 2 ] && JOBS=2; [ "$JOBS" -gt 12 ] && JOBS=12

OUT="$SRC/_artifacts"; rm -rf "$OUT"; mkdir -p "$OUT"
LT="x86_64-pc-linux-gnu"; WT="x86_64-w64-mingw32"
IMG="${FORGE_AUTOTOOLS_IMAGE:-coin-build:focal}"
log(){ echo "[build-hook] $*"; }

# Coin/binary name for package naming: the upstream daemon binary is <name>d. Fall back to dir name.
coin_name(){
  local d
  # The actual compiled daemon, looked up ONLY in the build OUTPUT dirs (not the whole tree, which
  # contains docs like README.md that also end in 'd') and required to be executable.
  d=$(find "$SRC/build/bin" "$SRC/build-win/bin" "$SRC/src" -maxdepth 1 -type f -perm -u+x \
        \( -name '*d' -o -name '*d.exe' \) ! -name 'test_*' ! -name 'bench_*' ! -name 'fuzz_*' 2>/dev/null | head -1)
  if [ -n "$d" ]; then basename "$d" | sed -E 's/\.exe$//; s/d$//'; else echo "coin-$(basename "$SRC")"; fi
}

DEPENDS_FLAGS="NO_QR=1 NO_UPNP=1 NO_NATPMP=1 NO_ZMQ=1 NO_USDT=1"   # Qt + wallet stay ON

# Shared SOURCES_PATH only  -  one download dir for every coin so the big Qt/boost source tarballs are fetched
# once. We deliberately DO NOT share BASE_CACHE (the built-package archive): cmake's generated *Config.cmake /
# toolchain files bake in the per-build absolute path ($SRC/depends/...), so a cached package from build-248
# reused by build-292 makes build-292 reference build-248's (deleted) depends prefix  -  the observed
# "No rule to make target .../build-248/.../libevent_core.a" / "tar: depends-cache/...: Cannot open" failures
# under concurrency. Each build now builds its own depends (from the shared, relocatable source downloads).
SCACHE="$HOME/forge/depends-sources"
mkdir -p "$SCACHE"
# Drop zero-byte source downloads (e.g. truncated when a disk filled) so depends re-fetches them cleanly.
find "$SCACHE" -type f -size 0 -delete 2>/dev/null || true
DEPENDS_FLAGS="$DEPENDS_FLAGS SOURCES_PATH=$SCACHE"

# Known depends-package source fixes applied before the depends build. Old libxkbcommon pins (e.g. eCash's
# 0.8.4) enable -Werror=array-bounds, which modern host gcc trips ("array subscript ... outside array
# bounds"), killing the whole Linux Qt depends build; newer depends already append -Wno-error, so inject it
# when an old pin lacks it. Idempotent; no-op when the package isn't present or already patched.
patch_depends_packages(){
  local lk="$SRC/depends/packages/libxkbcommon.mk"
  if [ -f "$lk" ] && ! grep -q 'Wno-error=array-bounds' "$lk"; then
    printf '\n$(package)_cflags += -Wno-error=array-bounds\n' >> "$lk"
    log "patched libxkbcommon.mk (+ -Wno-error=array-bounds)"
  fi
}

# One cmake attempt at a given GUI setting. gui=ON builds the full Qt GUI (needs the Qt depends); gui=OFF
# builds wallet-only (NO_QT depends  -  far smaller, no xcb/Qt). Returns 0 and emits a package on success.
cmake_attempt(){ # label HOST builddir gui(ON|OFF)
  local label="$1" host="$2" bdir="$3" gui="$4" nq=""
  [ "$gui" = OFF ] && nq="NO_QT=1"
  make -C depends HOST="$host" $DEPENDS_FLAGS $nq -j"$JOBS" >/dev/null 2>&1 || { log "$label depends FAILED (gui=$gui)"; return 1; }
  cmake -B "$bdir" -S . --toolchain "$SRC/depends/$host/toolchain.cmake" \
        -DBUILD_GUI="$gui" -DENABLE_WALLET=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF >/dev/null 2>&1 \
        || { log "$label configure FAILED (gui=$gui)"; return 1; }
  cmake --build "$bdir" -j"$JOBS" >/dev/null 2>&1 || { log "$label build FAILED (gui=$gui)"; return 1; }
  [ -d "$bdir/bin" ] || { log "$label: no $bdir/bin (gui=$gui)"; return 1; }
  local n; n=$(coin_name)
  if [ "$label" = windows ]; then
    ls "$bdir"/bin/*.exe >/dev/null 2>&1 || { log "$label: no .exe (gui=$gui)"; return 1; }
    ( cd "$bdir/bin" && zip -j "$OUT/$n-windows-x64.zip" *.exe >/dev/null ) && log "windows OK -> $n-windows-x64.zip (gui=$gui)"
  else
    tar -czf "$OUT/$n-linux-x64.tar.gz" -C "$bdir/bin" . && log "linux OK -> $n-linux-x64.tar.gz (gui=$gui)"
  fi
}

# cmake bases (modern forks): full Qt GUI if it builds, else fall back to a wallet-only daemon so an old/
# broken Qt depends (e.g. Pivx's Qt 5.9.7 on gcc-13, eCash's Qt xcb pre-condition) still ships SOMETHING.
build_cmake_linux(){
  log "linux (cmake+depends, GUI+wallet, -j$JOBS)"
  patch_depends_packages
  cmake_attempt linux "$LT" build ON && return 0
  log "linux: GUI build failed  -  retrying wallet-only (no Qt)"
  rm -rf "$SRC/build" "$SRC/depends/$LT" 2>/dev/null || true
  cmake_attempt linux "$LT" build OFF
}
build_cmake_windows(){
  log "windows (cmake+depends mingw, GUI+wallet, -j$JOBS)"
  cmake_attempt windows "$WT" build-win ON && return 0
  log "windows: GUI build failed  -  retrying wallet-only (no Qt)"
  rm -rf "$SRC/build-win" "$SRC/depends/$WT" 2>/dev/null || true
  cmake_attempt windows "$WT" build-win OFF
}

# Komodo (and Zcash-derived forks): build via the project's own zcutil/build.sh, which fetches/builds its
# vendored depends (BerkeleyDB 4.8, boost, libsodium, rust/cryptoconditions) and produces src/komodod +
# src/komodo-cli. The generic autotools path can't satisfy it ("libdb_cxx headers missing"). Daemon-only.
build_zcutil(){
  log "komodo/zcash (zcutil/build.sh, daemon-only, -j$JOBS)"
  chmod u+rwx zcutil/build.sh zcutil/*.sh 2>/dev/null || true
  ./zcutil/build.sh -j"$JOBS" || { log "zcutil build FAILED"; return 1; }
  rm -rf "$OUT/_pz"; mkdir -p "$OUT/_pz"
  local d; d=$(find src -maxdepth 1 -type f -perm -u+x \( -name 'komodod' -o -name '*d' \) ! -name 'test_*' ! -name 'bench_*' 2>/dev/null | head -1)
  [ -n "$d" ] || { log "zcutil: no daemon produced"; return 1; }
  cp "$d" "$OUT/_pz/"
  local c; c=$(find src -maxdepth 1 -type f -perm -u+x -name '*-cli' ! -name 'test_*' 2>/dev/null | head -1); [ -n "$c" ] && cp "$c" "$OUT/_pz/" || true
  local n; n=$(basename "$d" | sed -E 's/d$//')
  tar -czf "$OUT/$n-linux-x64.tar.gz" -C "$OUT/_pz" . && log "linux OK -> $n-linux-x64.tar.gz (zcutil)"; rm -rf "$OUT/_pz"
}

# GATE: some "autotools" forks are actually MODERN (Dash v23, Particl)  -  they require C++20 and
# boost >= 1.73, which the focal image's g++-10 / boost 1.71 cannot satisfy ("A compiler with support
# for C++20 language features is required."). Detect those by their configure.ac and route them to the
# HOST autotools+depends path (gcc-13). The OLD autotools forks (Litecoin, Dogecoin, Namecoin, ...) do
# NOT match and KEEP using the focal-docker path, which their old toolchain still needs.
needs_modern_autotools(){
  local ac="$SRC/configure.ac"
  [ -f "$ac" ] || return 1
  grep -qE 'AX_CXX_COMPILE_STDCXX\(\[?20' "$ac" && return 0
  # boost >= 1.73 (matches 1.73..1.99 and 2.x); old forks pin 1.47..1.72 and must NOT match.
  grep -qE 'AX_BOOST_BASE\(\[?(1\.(7[3-9]|[89][0-9])|[2-9]\.)' "$ac" && return 0
  return 1
}

# HOST autotools + depends (gcc-13). For modern autotools forks (Dash v23, Particl) the box's native
# gcc-13 fully supports C++20, and the fork's OWN depends/ supplies BDB 4.8, boost (>=1.73), libevent,
# etc.  -  so we build on the host exactly like the focal-docker autotools lane, but with no container and
# the modern toolchain. depends emits depends/<host>/share/config.site which selects the right compiler
# (native gcc/g++=gcc-13 for linux, x86_64-w64-mingw32-* for windows) and points configure at the depends
# prefix; we mirror the existing windows-autotools-in-docker lane's CONFIG_SITE approach for BOTH hosts.
# --with-incompatible-bdb is required because depends builds BDB 4.8 (binary-compatible legacy wallet).
build_host_autotools_depends(){
  log "modern autotools fork -> HOST gcc-13 + depends path"
  # autogen.sh runs `autoreconf --install --force`, which invokes libtoolize  -  needs libtool on the host.
  command -v libtoolize >/dev/null || command -v glibtoolize >/dev/null || { log "host autotools needs libtool (libtoolize missing)"; return 1; }
  if [ ! -d "$SRC/.git" ] && command -v git >/dev/null; then
    git -C "$SRC" init -q 2>/dev/null \
      && git -C "$SRC" add -A 2>/dev/null \
      && git -C "$SRC" -c user.email=build@forge -c user.name=forge commit -qm "forge build snapshot" 2>/dev/null \
      && log "seeded throwaway git repo (for genbuild.sh)" || true
  fi
  # --- Linux (x86_64-pc-linux-gnu) on host gcc-13 ---
  log "linux (host autotools depends, gcc-13, wallet, -j$JOBS)"
  if make -C "$SRC/depends" HOST="$LT" $DEPENDS_FLAGS NO_QT=1 -j"$JOBS" \
     && { cd "$SRC"; make distclean 2>/dev/null||true; mkdir -p m4; [ -f autogen.sh ] && ./autogen.sh; \
          CONFIG_SITE="$SRC/depends/$LT/share/config.site" ./configure --without-gui --enable-wallet \
            --with-incompatible-bdb --disable-tests --disable-bench \
          && { make -k -j"$JOBS" || make -k -j1 || true; }; }; then
    rm -rf "$OUT/_ph"; mkdir -p "$OUT/_ph"
    local d c t n
    d=$(find "$SRC/src" -maxdepth 1 -type f -perm -u+x -name '*d' ! -name '*.*' ! -name 'test_*' ! -name 'bench_*' 2>/dev/null|head -1)
    [ -n "$d" ] && cp "$d" "$OUT/_ph/"
    c=$(find "$SRC/src" -maxdepth 1 -type f -perm -u+x -name '*-cli' ! -name 'test_*' 2>/dev/null|head -1); [ -n "$c" ] && cp "$c" "$OUT/_ph/" || true
    t=$(find "$SRC/src" -maxdepth 1 -type f -perm -u+x -name '*-tx' ! -name 'test_*' 2>/dev/null|head -1); [ -n "$t" ] && cp "$t" "$OUT/_ph/" || true
    if [ -n "$d" ]; then
      n=$(basename "$d" | sed -E 's/d$//')
      tar -czf "$OUT/$n-linux-x64.tar.gz" -C "$OUT/_ph" . && log "linux OK -> $n-linux-x64.tar.gz (host autotools)"
    else
      log "linux host autotools: no daemon produced"
    fi
    rm -rf "$OUT/_ph"
  else
    log "linux host autotools FAILED"
  fi
  # --- Windows (x86_64-w64-mingw32) cross-compiled on host ---
  log "windows (host autotools depends mingw, wallet, -j$JOBS)"
  if make -C "$SRC/depends" HOST="$WT" $DEPENDS_FLAGS NO_QT=1 -j"$JOBS" \
     && { cd "$SRC"; make distclean 2>/dev/null||true; mkdir -p m4; [ -f autogen.sh ] && ./autogen.sh; \
          CONFIG_SITE="$SRC/depends/$WT/share/config.site" ./configure --prefix=/ --without-gui --enable-wallet \
            --with-incompatible-bdb --disable-tests --disable-bench \
          && { make -k -j"$JOBS" || make -k -j1 || true; }; }; then
    rm -rf "$OUT/_phw"; mkdir -p "$OUT/_phw"
    local d c t n
    d=$(find "$SRC/src" -maxdepth 1 -type f -name '*d.exe' ! -name 'test_*' 2>/dev/null|head -1)
    [ -n "$d" ] && cp "$d" "$OUT/_phw/"
    c=$(find "$SRC/src" -maxdepth 1 -type f -name '*-cli.exe' 2>/dev/null|head -1); [ -n "$c" ] && cp "$c" "$OUT/_phw/" || true
    t=$(find "$SRC/src" -maxdepth 1 -type f -name '*-tx.exe' 2>/dev/null|head -1); [ -n "$t" ] && cp "$t" "$OUT/_phw/" || true
    if [ -n "$d" ]; then
      n=$(basename "$d" | sed -E 's/d\.exe$//')
      ( cd "$OUT/_phw" && zip -j "$OUT/$n-windows-x64.zip" *.exe >/dev/null ) && log "windows OK -> $n-windows-x64.zip (host autotools)"
    else
      log "windows host autotools: no daemon exe produced"
    fi
    rm -rf "$OUT/_phw"
  else
    log "windows host autotools FAILED (non-fatal)"
  fi
  # Success if at least the linux package landed.
  ls "$OUT"/*-linux-x64.tar.gz >/dev/null 2>&1
}

# Autotools forks: build inside the focal image (older toolchain). Wallet ON; GUI off here (the
# focal image carries no Qt)  -  modern bases are cmake and get the full GUI above.
build_autotools(){
  command -v docker >/dev/null || { log "autotools needs docker"; return 1; }
  # Genbuild forks (e.g. Verge) run `git describe` in autogen.sh/share/genbuild.sh and FATAL when the staged
  # tree has no .git ("fatal: not a git repository"). Seed a throwaway repo so the version string resolves.
  if [ ! -d "$SRC/.git" ] && command -v git >/dev/null; then
    git -C "$SRC" init -q 2>/dev/null \
      && git -C "$SRC" add -A 2>/dev/null \
      && git -C "$SRC" -c user.email=build@forge -c user.name=forge commit -qm "forge build snapshot" 2>/dev/null \
      && log "seeded throwaway git repo (for genbuild.sh)" || true
  fi
  # NOTE: the package name is derived from the ACTUAL built daemon INSIDE the container, AFTER the compile.
  # `mkdir -p m4` heads off the common "aclocal: couldn't open directory 'm4'" autogen failure. CXX=g++-10 is
  # selected when present so C++20 forks (Particl) pass their compiler probe (focal's default g++-9 fails it).
  log "linux (autotools in $IMG, wallet)"
  docker run --rm --user 1000:1000 -e HOME=/tmp -v "$SRC":/src -v "$OUT":/out -v "$SCACHE":"$SCACHE" "$IMG" bash -lc '
    set -e; cd /src; make distclean 2>/dev/null||true; mkdir -p m4; [ -f autogen.sh ] && ./autogen.sh;
    command -v g++-10 >/dev/null && export CXX=g++-10 CC=gcc-10;
    [ -d /opt/db4.8/include ] && export CPPFLAGS="-I/opt/db4.8/include${CPPFLAGS:+ $CPPFLAGS}" LDFLAGS="-L/opt/db4.8/lib${LDFLAGS:+ $LDFLAGS}";
    ./configure --without-gui --enable-wallet --with-incompatible-bdb --disable-tests --disable-bench;
    make -k -j'"$JOBS"' || make -k -j1 || true;
    rm -rf /out/_p; mkdir -p /out/_p;
    d=$(find src -maxdepth 1 -type f -perm -u+x -name "*d" ! -name "*.*" ! -name "test_*" ! -name "bench_*"|head -1); [ -n "$d" ]&&cp "$d" /out/_p/;
    c=$(find src -maxdepth 1 -type f -perm -u+x -name "*-cli" ! -name "test_*"|head -1); [ -n "$c" ]&&cp "$c" /out/_p/||true;
    t=$(find src -maxdepth 1 -type f -perm -u+x -name "*-tx" ! -name "test_*"|head -1); [ -n "$t" ]&&cp "$t" /out/_p/||true;
    [ -n "$d" ] || { echo no-daemon 1>&2; exit 7; }
    n=$(basename "$d" | sed -E "s/d$//");
    tar -czf "/out/$n-linux-x64.tar.gz" -C /out/_p .; rm -rf /out/_p' && log "linux OK" || { log "linux autotools FAILED"; return 1; }
  log "windows (autotools depends mingw in $IMG, wallet)"
  # Mount the shared SOURCES_PATH ($SCACHE) into the container at the SAME path so the in-container depends
  # build can write its download-stamps there. Without this the container (HOME=/tmp, user 1000) tries to
  # mkdir the host path /home/ubuntu/... and fails "Permission denied" -> the whole windows depends aborts.
  docker run --rm --user 1000:1000 -e HOME=/tmp -v "$SRC":/src -v "$OUT":/out -v "$SCACHE":"$SCACHE" "$IMG" bash -lc '
    set -e; cd /src; make distclean 2>/dev/null||true;
    make -C depends HOST='"$WT"' '"$DEPENDS_FLAGS"' NO_QT=1 -j'"$JOBS"';
    mkdir -p m4; [ -f autogen.sh ] && ./autogen.sh;
    command -v g++-10 >/dev/null && export CXX=g++-10 CC=gcc-10;
    CONFIG_SITE=/src/depends/'"$WT"'/share/config.site ./configure --prefix=/ --without-gui --enable-wallet --with-incompatible-bdb --disable-tests --disable-bench;
    make -k -j'"$JOBS"' || make -k -j1 || true;
    rm -rf /out/_pw; mkdir -p /out/_pw;
    d=$(find src -maxdepth 1 -type f -name "*d.exe" ! -name "test_*"|head -1); [ -n "$d" ]&&cp "$d" /out/_pw/;
    c=$(find src -maxdepth 1 -type f -name "*-cli.exe"|head -1); [ -n "$c" ]&&cp "$c" /out/_pw/||true;
    t=$(find src -maxdepth 1 -type f -name "*-tx.exe"|head -1); [ -n "$t" ]&&cp "$t" /out/_pw/||true;
    [ -n "$d" ] || { echo no-daemon-exe 1>&2; exit 9; }
    n=$(basename "$d" | sed -E "s/d\.exe$//");
    (cd /out/_pw && zip -j "/out/$n-windows-x64.zip" *.exe); rm -rf /out/_pw' && log "windows OK" || log "windows autotools FAILED (non-fatal)"
}

# Bound disk accumulation BEFORE we start: from SIBLING build dirs older than 2h, delete everything EXCEPT
# _artifacts  -  frees the source trees but KEEPS the produced wallet packages (the deliverable) so they're
# never lost to the prune even if harvesting is lagging. mmin +120 never touches an actively-writing dir.
find "$(dirname "$SRC")" -maxdepth 1 -name 'build-*' -type d -mmin +120 ! -path "$SRC" 2>/dev/null | while read -r _d; do
  find "$_d" -mindepth 1 -maxdepth 1 ! -name '_artifacts' -exec rm -rf {} + 2>/dev/null || true
done

# A "real" cmake project  -  NOT a CLion/IDE stub. Dash (and some masternode forks) ship a CMakeLists.txt
# that declares "not meant to actually work" purely for IDE symbol resolution; those are AUTOTOOLS projects
# and must NOT take the cmake+depends path (which then looks for a depends/<host>/toolchain.cmake that the
# autotools depends never generates -> "CMAKE_MAKE_PROGRAM is not set"). Treat such stubs as non-cmake.
is_real_cmake(){ [ -f "$SRC/CMakeLists.txt" ] && ! grep -qiE 'not meant to actually work|not intended to|for ide|symbol resolution' "$SRC/CMakeLists.txt"; }

if [ -f "$SRC/zcutil/build.sh" ]; then
  build_zcutil || true
elif is_real_cmake; then
  [ -d "$SRC/depends" ] || { log "cmake base but no depends/ dir"; }
  build_cmake_linux || true
  build_cmake_windows || true
elif needs_modern_autotools && [ -d "$SRC/depends" ]; then
  # Modern autotools forks (Dash v23, Particl): C++20 / boost>=1.73  -  the focal image's g++-10 can't
  # build them. Use the HOST gcc-13 with the fork's own depends/ for Linux + Windows.
  build_host_autotools_depends || true
else
  build_autotools || true
fi

# Reclaim disk NOW: the per-build depends/ (multi-GB Qt/boost/libevent build trees) + build/ + build-win/
# are disposable once the packages are in _artifacts  -  the REUSABLE bits live in the SHARED
# $HOME/forge/depends-sources (downloads), which this never touches. Without this, ~1GB+ accrues per build
# and fills the box. Keep _artifacts ($OUT) so the agent can still deliver the wallets.
rm -rf "$SRC/depends" "$SRC/build" "$SRC/build-win" 2>/dev/null || true

if ls "$OUT"/*-x64.* >/dev/null 2>&1; then
  log "DONE: $(ls -1 "$OUT" | tr '\n' ' ')"
  exit 0
fi
echo "[build-hook] no wallet packages produced" >&2
exit 7
