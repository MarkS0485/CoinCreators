set -u
echo "=== before ==="
du -sh ~/Build/Linux ~/Build/Windows 2>/dev/null
echo "=== strip Linux ELF ==="
for f in ~/Build/Linux/*; do strip "$f" && echo "stripped $(basename "$f")"; done
echo "=== strip Windows PE (mingw) ==="
for f in ~/Build/Windows/*.exe; do x86_64-w64-mingw32-strip "$f" && echo "stripped $(basename "$f")"; done
echo "=== after ==="
du -sh ~/Build/Linux ~/Build/Windows 2>/dev/null
ls -la ~/Build/Linux
ls -la ~/Build/Windows
