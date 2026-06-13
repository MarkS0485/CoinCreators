#!/usr/bin/env bash
# Forge agent FORGE_BUILD_HOOK — compile a generated coin source tree into Windows + Linux
# GUI wallet packages (Qt GUI + wallet ON), self-contained via the Bitcoin `depends` system so
# no host Qt/lib versions are needed. Mirrors the portal WalletCompiler recipes.
#
# Invoked by the agent as:  build-hook.sh <srcDir> <algorithm>
#   $1 = generated coin source dir (contains CMakeLists.txt or autogen.sh + depends/)
#   $2 = algorithm (informational)
# Produces packages under <srcDir>/_artifacts/ :  <coin>-linux-x64.tar.gz, <coin>-windows-x64.zip
# Exit 0 if at least one package was produced; non-zero otherwise.
set -uo pipefail
SRC="${1:?srcDir required}"; ALGO="${2:-}"
cd "$SRC" || { echo "[build-hook] srcDir '$SRC' missing" >&2; exit 2; }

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
  d=$(find "$SRC" -maxdepth 3 -type f \( -name '*d' -o -name '*d.exe' \) ! -name 'test_*' ! -name 'bench_*' 2>/dev/null | head -1)
  if [ -n "$d" ]; then basename "$d" | sed -E 's/\.exe$//; s/d$//'; else basename "$SRC"; fi
}

DEPENDS_FLAGS="NO_QR=1 NO_UPNP=1 NO_NATPMP=1 NO_ZMQ=1 NO_USDT=1"   # Qt + wallet stay ON

build_cmake_linux(){
  log "linux (cmake+depends, GUI+wallet, -j$JOBS)"
  make -C depends HOST=$LT $DEPENDS_FLAGS -j"$JOBS" >/dev/null || { log "linux depends FAILED"; return 1; }
  cmake -B build -S . --toolchain "$SRC/depends/$LT/toolchain.cmake" \
        -DBUILD_GUI=ON -DENABLE_WALLET=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF >/dev/null || { log "linux configure FAILED"; return 1; }
  cmake --build build -j"$JOBS" || { log "linux build FAILED"; return 1; }
  [ -d build/bin ] || { log "linux: no build/bin"; return 1; }
  local n; n=$(coin_name)
  tar -czf "$OUT/$n-linux-x64.tar.gz" -C build/bin . && log "linux OK -> $n-linux-x64.tar.gz"
}

build_cmake_windows(){
  log "windows (cmake+depends mingw, GUI+wallet, -j$JOBS)"
  make -C depends HOST=$WT $DEPENDS_FLAGS -j"$JOBS" >/dev/null || { log "win depends FAILED"; return 1; }
  cmake -B build-win -S . --toolchain "$SRC/depends/$WT/toolchain.cmake" \
        -DBUILD_GUI=ON -DENABLE_WALLET=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF >/dev/null || { log "win configure FAILED"; return 1; }
  cmake --build build-win -j"$JOBS" || { log "win build FAILED"; return 1; }
  local exes n; exes=$(ls build-win/bin/*.exe 2>/dev/null); [ -n "$exes" ] || { log "win: no .exe"; return 1; }
  n=$(coin_name)
  ( cd build-win/bin && zip -j "$OUT/$n-windows-x64.zip" *.exe >/dev/null ) && log "windows OK -> $n-windows-x64.zip"
}

# Autotools forks: build inside the focal image (older toolchain). Wallet ON; GUI off here (the
# focal image carries no Qt) — modern bases are cmake and get the full GUI above.
build_autotools(){
  command -v docker >/dev/null || { log "autotools needs docker"; return 1; }
  local n; n=$(coin_name)
  log "linux (autotools in $IMG, wallet)"
  docker run --rm --user 1000:1000 -e HOME=/tmp -v "$SRC":/src -v "$OUT":/out "$IMG" bash -lc '
    set -e; cd /src; make distclean 2>/dev/null||true; [ -f autogen.sh ] && ./autogen.sh;
    ./configure --without-gui --enable-wallet --disable-tests --disable-bench;
    make -k -j'"$JOBS"' || make -k -j1 || true;
    rm -rf /out/_p; mkdir -p /out/_p;
    d=$(find src -maxdepth 1 -type f -perm -u+x -name "*d" ! -name "*.*" ! -name "test_*" ! -name "bench_*"|head -1); [ -n "$d" ]&&cp "$d" /out/_p/;
    c=$(find src -maxdepth 1 -type f -perm -u+x -name "*-cli" ! -name "test_*"|head -1); [ -n "$c" ]&&cp "$c" /out/_p/||true;
    t=$(find src -maxdepth 1 -type f -perm -u+x -name "*-tx" ! -name "test_*"|head -1); [ -n "$t" ]&&cp "$t" /out/_p/||true;
    ls /out/_p/*d >/dev/null 2>&1||{ echo no-daemon 1>&2; exit 7; }
    tar -czf "/out/'"$n"'-linux-x64.tar.gz" -C /out/_p .; rm -rf /out/_p' && log "linux OK" || { log "linux autotools FAILED"; return 1; }
  log "windows (autotools depends mingw in $IMG, wallet)"
  docker run --rm --user 1000:1000 -e HOME=/tmp -v "$SRC":/src -v "$OUT":/out "$IMG" bash -lc '
    set -e; cd /src; make distclean 2>/dev/null||true;
    make -C depends HOST='"$WT"' '"$DEPENDS_FLAGS"' NO_QT=1 -j'"$JOBS"';
    [ -f autogen.sh ] && ./autogen.sh;
    CONFIG_SITE=/src/depends/'"$WT"'/share/config.site ./configure --prefix=/ --without-gui --enable-wallet --disable-tests --disable-bench;
    make -k -j'"$JOBS"' || make -k -j1 || true;
    rm -rf /out/_pw; mkdir -p /out/_pw;
    d=$(find src -maxdepth 1 -type f -name "*d.exe" ! -name "test_*"|head -1); [ -n "$d" ]&&cp "$d" /out/_pw/;
    c=$(find src -maxdepth 1 -type f -name "*-cli.exe"|head -1); [ -n "$c" ]&&cp "$c" /out/_pw/||true;
    t=$(find src -maxdepth 1 -type f -name "*-tx.exe"|head -1); [ -n "$t" ]&&cp "$t" /out/_pw/||true;
    ls /out/_pw/*d.exe >/dev/null 2>&1||{ echo no-daemon-exe 1>&2; exit 9; }
    (cd /out/_pw && zip -j "/out/'"$n"'-windows-x64.zip" *.exe); rm -rf /out/_pw' && log "windows OK" || log "windows autotools FAILED (non-fatal)"
}

if [ -f "$SRC/CMakeLists.txt" ]; then
  [ -d "$SRC/depends" ] || { log "cmake base but no depends/ dir"; }
  build_cmake_linux || true
  build_cmake_windows || true
else
  build_autotools || true
fi

if ls "$OUT"/*-x64.* >/dev/null 2>&1; then
  log "DONE: $(ls -1 "$OUT" | tr '\n' ' ')"
  exit 0
fi
echo "[build-hook] no wallet packages produced" >&2
exit 7
