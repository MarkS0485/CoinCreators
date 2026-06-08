set -u
cd "$HOME/CoinCreators" || exit 1
export PATH="$HOME/.dotnet:$PATH"
export CCACHE_DIR="$HOME/.ccache"
LOG="$HOME/buildlog.txt"
BASE="$HOME/base-bitcoin"
OUT="$HOME/out/moon"
RECIPE="$HOME/CoinCreators/samples/mvp-moon.json"
COLLECT="$HOME/Build/Linux"
last=""

echo "=== continuous build (GUI+wallet) started $(date -u +%FT%TZ) ===" > "$LOG"

while true; do
  if ! git fetch -q origin master 2>>"$LOG"; then sleep 20; continue; fi
  remote="$(git rev-parse origin/master 2>/dev/null)"
  if [ "$remote" = "$last" ]; then sleep 15; continue; fi
  last="$remote"
  git reset --hard -q origin/master
  sha="$(echo "$remote" | cut -c1-8)"
  bl="$HOME/build-$sha.log"

  {
    echo ""
    echo "############################################################"
    echo "# BUILD  $(date -u +%FT%TZ)   commit $sha"
    echo "#  $(git log -1 --pretty=%s)"
    echo "############################################################"
  } >> "$LOG"

  if ! dotnet build CoinCreators.slnx -c Release > "$bl" 2>&1; then
    echo "## RESULT: GENERATOR_BUILD_FAILED (see build-$sha.log)" >> "$LOG"
    grep -E 'error' "$bl" | head -20 >> "$LOG"; continue
  fi

  rm -rf "$OUT"
  if ! dotnet run -c Release --project src/CoinCreators.Cli -- \
        new --recipe "$RECIPE" --base "$BASE" --out "$OUT" >> "$bl" 2>&1; then
    echo "## RESULT: GENERATE_FAILED" >> "$LOG"; tail -25 "$bl" >> "$LOG"; continue
  fi

  if ! cmake -B "$OUT/build" -S "$OUT" \
        -DBUILD_GUI=ON -DENABLE_WALLET=ON -DBUILD_WALLET_TOOL=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF \
        -DENABLE_HARDENING=ON -DCMAKE_CXX_COMPILER_LAUNCHER=ccache >> "$bl" 2>&1; then
    echo "## RESULT: CMAKE_CONFIGURE_FAILED ---- tail ----" >> "$LOG"; tail -40 "$bl" >> "$LOG"; continue
  fi

  t0=$(date +%s)
  # Build all enabled executables (daemon, cli, GUI, tx/util/wallet) — no explicit target list,
  # so a target that isn't configured can't abort the build.
  if cmake --build "$OUT/build" -j28 >> "$bl" 2>&1; then
    dt=$(( $(date +%s) - t0 ))
    warns="$(grep -c -iE ': warning:' "$bl" || true)"
    mkdir -p "$COLLECT"; rm -f "$COLLECT"/*
    find "$OUT/build/bin" -maxdepth 1 -type f -exec cp {} "$COLLECT"/ \;
    # Strip debug symbols — release-sized artifacts (a debug bitcoind/qt is ~10-20x larger).
    strip "$COLLECT"/* 2>/dev/null || true
    echo "## RESULT: BUILD_OK  ${dt}s  warnings=$warns" >> "$LOG"
    echo "## Build/Linux:" >> "$LOG"
    ls -la "$COLLECT" | awk 'NR>1{print "##   "$5"  "$9}' >> "$LOG"
  else
    dt=$(( $(date +%s) - t0 ))
    echo "## RESULT: BUILD_FAILED  ${dt}s  ---- real errors ----" >> "$LOG"
    grep -iE ': error:|undefined reference|fatal error|No rule to make|ld returned' "$bl" | grep -v 'Performing Test' | head -40 >> "$LOG"
  fi
done
