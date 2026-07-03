#!/usr/bin/env bash
# GROUNDWORK (do not run as part of normal CI): provision the box for GPU/CPU mainnet-difficulty
# sampling of generated coins on the RTX A6000. Installs the CUDA toolkit (nvcc), builds ccminer
# (tpruvot) for the GPU-friendly algorithms, and cpuminer-opt for the rest. This is the heavy,
# one-off setup behind the "GPU sampling" tier in docs/design/deep-validation.md  -  trigger it before
# a monster-build sampling run, not on every build.
#
#   bash box-setup-gpu-miner.sh
#
# After this, point a miner at a generated coin's daemon via getblocktemplate solo mining, e.g.:
#   ccminer -a groestl   -o http://127.0.0.1:<rpcport> -O <rpcuser>:<rpcpass> --coinbase-addr <ADDR> --no-stratum
#   cpuminer -a scrypt   -o http://127.0.0.1:<rpcport> -O <rpcuser>:<rpcpass> --coinbase-addr <ADDR>
# (rpcuser/pass: set -rpcuser/-rpcpass on the daemon, or read the .cookie in the datadir.)
set -uo pipefail
export DEBIAN_FRONTEND=noninteractive
LOG="$HOME/gpu-miner-setup.log"; exec > >(tee -a "$LOG") 2>&1
echo "=== GPU MINER SETUP $(date -u +%FT%TZ) ==="

step(){ echo; echo "### $* $(date -u +%T)"; }

step "CUDA toolkit (nvcc) for the A6000 (sm_86)"
if ! command -v nvcc >/dev/null 2>&1; then
  # Ubuntu 24.04 ships a recent CUDA toolkit in the archive (sufficient for sm_86 / Ampere).
  sudo apt-get update -qq
  sudo apt-get install -y -qq nvidia-cuda-toolkit || echo "## CUDA_TOOLKIT_FAIL (try the NVIDIA cuda repo .deb instead)"
fi
nvcc --version 2>/dev/null | tail -1 && echo "## NVCC_OK" || echo "## NVCC_MISSING"

step "ccminer (tpruvot)  -  GPU algos: groestl, x11, x16r, lyra2v2/lyra2rev2, neoscrypt, skein, qubit, blake2s, myr-groestl, x17, ..."
sudo apt-get install -y -qq build-essential automake autotools-dev libcurl4-openssl-dev \
  libjansson-dev libssl-dev libgmp-dev zlib1g-dev git >/dev/null 2>&1 || true
if [ ! -x "$HOME/ccminer/ccminer" ]; then
  rm -rf "$HOME/ccminer"
  git clone --depth 1 https://github.com/tpruvot/ccminer "$HOME/ccminer" >/dev/null 2>&1
  ( cd "$HOME/ccminer"
    # Target Ampere (A6000 = sm_86). Older ccminer build scripts default to lower SMs; override.
    sed -i 's/-gencode=arch=compute_[0-9]*,code=sm_[0-9]*/-gencode=arch=compute_86,code=sm_86/g' Makefile.am 2>/dev/null || true
    ./build.sh ) >/dev/null 2>&1
fi
[ -x "$HOME/ccminer/ccminer" ] && echo "## CCMINER_OK" || echo "## CCMINER_FAIL (A6000 needs CUDA>=11; check nvcc + sm_86 gencode in Makefile.am)"

step "cpuminer-opt (CPU, AVX2)  -  covers scrypt/sha256d/lyra2rev2/neoscrypt/x11/x16r/groestl/... as a fallback / for algos ccminer lacks"
if [ ! -x "$HOME/cpuminer-opt/cpuminer" ]; then
  rm -rf "$HOME/cpuminer-opt"
  git clone --depth 1 https://github.com/JayDDee/cpuminer-opt "$HOME/cpuminer-opt" >/dev/null 2>&1
  ( cd "$HOME/cpuminer-opt"; ./build.sh ) >/dev/null 2>&1
fi
[ -x "$HOME/cpuminer-opt/cpuminer" ] && echo "## CPUMINER_OK" || echo "## CPUMINER_FAIL"

echo; echo "=== GPU MINER SETUP COMPLETE $(date -u +%FT%TZ) ==="
echo "## GPU_MINER_SETUP_DONE"
