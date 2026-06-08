#!/usr/bin/env bash
set -euo pipefail
mkdir -p ~/.ssh && chmod 700 ~/.ssh
if [ ! -f ~/.ssh/coincreators_deploy ]; then
  ssh-keygen -t ed25519 -f ~/.ssh/coincreators_deploy -N "" -C "coincreators-buildbox" >/dev/null
fi
# Use this key for github.com, headless and non-interactive.
cat > ~/.ssh/config <<'EOF'
Host github.com
  HostName github.com
  User git
  IdentityFile ~/.ssh/coincreators_deploy
  IdentitiesOnly yes
  StrictHostKeyChecking accept-new
EOF
chmod 600 ~/.ssh/config
git config --global user.name "MarkS0485"
git config --global user.email "MarkS0485@users.noreply.github.com"
git config --global init.defaultBranch master
echo "PUBKEY:"
cat ~/.ssh/coincreators_deploy.pub
