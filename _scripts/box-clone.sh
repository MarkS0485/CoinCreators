set -u
cat > ~/.ssh/config <<'EOF'
Host github.com
  HostName github.com
  User git
  IdentityFile ~/.ssh/github
  IdentitiesOnly yes
  StrictHostKeyChecking accept-new
EOF
chmod 600 ~/.ssh/config
echo "--- config ---"
cat ~/.ssh/config
echo "--- auth (expect: Hi MarkS0485) ---"
timeout 15 ssh -T -o BatchMode=yes git@github.com 2>&1 | head -3
echo "--- clone ---"
rm -rf ~/Forge
git clone git@github.com:JACK-Just-Another-Crypto-Kit/Forge.git ~/Forge 2>&1 | tail -4
echo "--- files ---"
ls ~/Forge 2>/dev/null | head
