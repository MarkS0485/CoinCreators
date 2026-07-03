set -uo pipefail
LOG="$HOME/setup.log"
echo "=== Norway box setup $(date -u +%FT%TZ) ===" > "$LOG"
export DEBIAN_FRONTEND=noninteractive

echo ">>> apt deps (native build + autotools + Qt5 + docker + tools)" | tee -a "$LOG"
sudo apt-get update -qq >>"$LOG" 2>&1
sudo apt-get install -y -qq \
  build-essential cmake pkgconf python3 \
  libtool autotools-dev automake bsdmainutils \
  libevent-dev libboost-all-dev libssl-dev libgmp-dev libsodium-dev libdb5.3++-dev \
  qtbase5-dev qttools5-dev qttools5-dev-tools libqrencode-dev libsqlite3-dev \
  jq ccache curl ca-certificates git docker.io >>"$LOG" 2>&1
sudo systemctl enable --now docker >>"$LOG" 2>&1 || true
sudo usermod -aG docker ubuntu || true

echo ">>> .NET 10 SDK" | tee -a "$LOG"
curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet" >>"$LOG" 2>&1
export PATH="$HOME/.dotnet:$PATH"
grep -q 'HOME/.dotnet' ~/.bashrc || echo 'export PATH=$HOME/.dotnet:$PATH' >> ~/.bashrc

echo ">>> github ssh + clone" | tee -a "$LOG"
chmod 600 ~/.ssh/github
cat > ~/.ssh/config <<EOF
Host github.com
  IdentityFile ~/.ssh/github
  StrictHostKeyChecking accept-new
EOF
chmod 600 ~/.ssh/config
git config --global user.name MarkS0485
git config --global user.email MarkS0485@users.noreply.github.com
git config --global --add safe.directory "$HOME/Forge"
if [ -d "$HOME/Forge/.git" ]; then
  cd "$HOME/Forge" && git pull -q origin master >>"$LOG" 2>&1
else
  cd "$HOME" && git clone git@github.com:JACK-Just-Another-Crypto-Kit/Forge.git >>"$LOG" 2>&1
fi

echo ">>> slack notifications (build status -> Slack)" | tee -a "$LOG"
# Reusable helper any build script can call: `slack-notify "#chan" "text"`. The TOKEN is read from
# the provision-time environment (SLACK_TOKEN) and persisted to ~/.forge-env (chmod 600)  -  it is
# NEVER stored in this committed script. Export SLACK_TOKEN before running setup to enable posting.
sudo tee /usr/local/bin/slack-notify >/dev/null <<'SN'
#!/usr/bin/env bash
# slack-notify "#channel" "text"  -  best-effort Slack post; reads SLACK_TOKEN (or ~/.forge-env).
[ -n "${SLACK_TOKEN:-}" ] || { [ -f "$HOME/.forge-env" ] && . "$HOME/.forge-env"; }
[ -n "${SLACK_TOKEN:-}" ] || { echo "slack-notify: SLACK_TOKEN unset" >&2; exit 0; }
ch="${1:-#server-messages}"; text="${2:-}"
payload=$(python3 -c 'import json,sys;print(json.dumps({"channel":sys.argv[1],"text":sys.argv[2]}))' "$ch" "$text")
curl -sS -H "Authorization: Bearer $SLACK_TOKEN" -H "Content-type: application/json; charset=utf-8" \
  -X POST https://slack.com/api/chat.postMessage --data "$payload" 2>/dev/null
SN
sudo chmod +x /usr/local/bin/slack-notify
if [ -n "${SLACK_TOKEN:-}" ]; then
  ( umask 077; cat > "$HOME/.forge-env" <<EOF
# Slack token for box build notifications  -  injected at provision time, NOT committed. chmod 600.
export SLACK_TOKEN='${SLACK_TOKEN}'
export SLACK_SERVER_CH='${SLACK_SERVER_CH:-#server-messages}'
export SLACK_FORGE_CH='${SLACK_FORGE_CH:-#forge-errors}'
EOF
  )
  chmod 600 "$HOME/.forge-env"
  for rc in "$HOME/.bashrc" "$HOME/.profile"; do grep -q forge-env "$rc" 2>/dev/null || echo '[ -f ~/.forge-env ] && . ~/.forge-env' >> "$rc"; done
  echo "  slack: SLACK_TOKEN persisted to ~/.forge-env; slack-notify ready" | tee -a "$LOG"
else
  echo "  slack: SLACK_TOKEN not in provision env  -  helper installed but DISABLED (export SLACK_TOKEN and re-run to enable)" | tee -a "$LOG"
fi

echo ">>> versions" | tee -a "$LOG"
{ echo "dotnet: $("$HOME/.dotnet/dotnet" --version 2>&1)"; echo "docker: $(sudo docker --version 2>&1)"; echo "qt5: $(pkg-config --modversion Qt5Core 2>&1)"; } | tee -a "$LOG"
echo "## SETUP_DONE" | tee -a "$LOG"
