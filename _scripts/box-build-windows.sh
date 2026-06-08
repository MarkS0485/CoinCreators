set -euo pipefail
export PATH="$HOME/.dotnet:$PATH"
HOST=x86_64-w64-mingw32

echo "===STAGE depends ($HOST) — long==="
make -C "$HOME/base-bitcoin/depends" HOST=$HOST NO_QT=1 -j28

TOOLCHAIN="$HOME/base-bitcoin/depends/$HOST/toolchain.cmake"
echo "toolchain: $TOOLCHAIN"
ls -la "$TOOLCHAIN"

echo "===STAGE cmake-configure-win==="
rm -rf "$HOME/out/moon/build-win"
cmake -B "$HOME/out/moon/build-win" -S "$HOME/out/moon" --toolchain "$TOOLCHAIN" \
  -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF

echo "===STAGE cmake-build-win==="
cmake --build "$HOME/out/moon/build-win" -j28 --target bitcoind bitcoin-cli

echo "===RESULT==="
EXE="$(find "$HOME/out/moon/build-win" -name 'bitcoind.exe' | head -1)"
echo "exe: $EXE"
file "$EXE"
ls -la "$EXE"
echo "===WINDOWS BUILD DONE==="
