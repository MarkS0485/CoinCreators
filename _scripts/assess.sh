#!/usr/bin/env bash
echo "=== OS ==="; . /etc/os-release; echo "$PRETTY_NAME"
echo "=== CPU ==="; nproc
echo "=== RAM ==="; free -h | head -2
echo "=== DISK ==="; df -h / | tail -1
echo "=== TOOLS ==="
for t in git gcc g++ cmake make dotnet gh curl ccache x86_64-w64-mingw32-gcc clang python3; do
  printf '%-26s ' "$t"
  if command -v "$t" >/dev/null 2>&1; then "$t" --version 2>/dev/null | head -1; else echo MISSING; fi
done
echo "=== GPU ==="; nvidia-smi --query-gpu=name,memory.total --format=csv,noheader 2>/dev/null || echo "no nvidia-smi"
echo "=== sudo ==="; sudo -n true 2>/dev/null && echo "passwordless sudo OK" || echo "sudo needs password"
