#!/usr/bin/env bash
set -euo pipefail
echo ">>> apt update + install build toolchain"
export DEBIAN_FRONTEND=noninteractive
sudo apt-get update -qq
# Native build deps + depends-system prereqs + mingw (Windows cross) + ccache
sudo apt-get install -y -qq \
  build-essential cmake pkgconf python3 curl ca-certificates git ccache \
  libevent-dev libboost-dev libsqlite3-dev \
  automake libtool bison byacc patch \
  g++-mingw-w64-x86-64 mingw-w64-tools >/dev/null
echo ">>> select posix mingw threading model"
sudo update-alternatives --set x86_64-w64-mingw32-g++ /usr/bin/x86_64-w64-mingw32-g++-posix || true
sudo update-alternatives --set x86_64-w64-mingw32-gcc /usr/bin/x86_64-w64-mingw32-gcc-posix || true

echo ">>> install .NET SDK 10.0"
if ! command -v dotnet >/dev/null 2>&1 && [ ! -x "$HOME/.dotnet/dotnet" ]; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet"
fi
export PATH="$HOME/.dotnet:$PATH"
grep -q 'HOME/.dotnet' "$HOME/.bashrc" || echo 'export PATH="$HOME/.dotnet:$PATH"' >> "$HOME/.bashrc"

echo ">>> versions"
cmake --version | head -1
x86_64-w64-mingw32-g++ --version | head -1
"$HOME/.dotnet/dotnet" --version
ccache --version | head -1
echo ">>> DONE box-setup"
