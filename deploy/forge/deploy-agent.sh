#!/usr/bin/env bash
# =============================================================================
# deploy-agent.sh  -  turn a provisioned build-box into a running Forge build AGENT.
#
# Run ON the build box AFTER its cloud-init (server-setup.sh) has installed the
# toolchain + Docker + coin-build:focal image + the forge hooks. Idempotent.
#
# It: clones the repo, publishes Forge.Agent self-contained, installs it to
# /opt/forge-agent, (re)stages the build/publish hooks + the Python `imp` shim,
# writes /home/ubuntu/forge/agent.env, and installs+starts the systemd unit.
#
# Config via env (the orchestrator injects these):
#   FORGE_PORTAL_URL          wss://<portal-ip>:5443/forge/agent
#   FORGE_AGENT_ID            this box's agent id (must match a portal allow-list / cloud secret)
#   FORGE_AGENT_SECRET        >=32-byte shared HMAC secret
#   FORGE_ARTIFACT_SIGNING_KEY signing key for published artifacts
#   FORGE_JOB_SLOTS           concurrent builds this box runs (== portal capacity; default by RAM)
#   GH_TOKEN                  PAT to clone the private repo (to build the agent)
# Optional: FOUNDRY_REPO (default MarkS0485/CoinCreators), FORGE_RAM_GB (auto-detected).
# =============================================================================
set -euo pipefail
log(){ printf '\033[1;36m==>\033[0m %s\n' "$*"; }
SUDO=""; [ "$(id -u)" -ne 0 ] && SUDO="sudo"

: "${FORGE_PORTAL_URL:?set FORGE_PORTAL_URL}"
: "${FORGE_AGENT_ID:?set FORGE_AGENT_ID}"
: "${FORGE_AGENT_SECRET:?set FORGE_AGENT_SECRET}"

ROOT=/home/ubuntu/forge
SRC=/home/ubuntu/forge-src
REPO="https://github.com/${FOUNDRY_REPO:-MarkS0485/CoinCreators}.git"
[ -n "${GH_TOKEN:-}" ] && REPO="https://x-access-token:${GH_TOKEN}@github.com/${FOUNDRY_REPO:-MarkS0485/CoinCreators}.git"
export PATH="$PATH:/usr/share/dotnet:/home/ubuntu/.dotnet"
mkdir -p "$ROOT"/{work,bases,depends-sources,depends-cache}

# --- cores/RAM: portal capacity == FORGE_CORES under BuildEngine:CoresPerSlot=1, so set CORES = slots. ---
RAM_GB="${FORGE_RAM_GB:-$(awk '/MemTotal/{printf "%d", $2/1024/1024}' /proc/meminfo 2>/dev/null || echo 8)}"
SLOTS="${FORGE_JOB_SLOTS:-$(( RAM_GB/8 > 0 ? RAM_GB/8 : 1 ))}"   # ~8GB per heavy Qt build
log "agent ${FORGE_AGENT_ID}: ${SLOTS} slot(s), ${RAM_GB}GB RAM -> FORGE_CORES=${SLOTS} (==capacity)"

# --- 1) build + install the agent binary ---
log "cloning + publishing Forge.Agent"
if [ -d "$SRC/.git" ]; then git -C "$SRC" pull --ff-only; else git clone --depth 1 "$REPO" "$SRC"; fi
dotnet publish "$SRC/src/Forge.Agent/Forge.Agent.csproj" -c Release -r linux-x64 --self-contained true -o /tmp/forge-agent-pub
$SUDO mkdir -p /opt/forge-agent
$SUDO cp -a /tmp/forge-agent-pub/. /opt/forge-agent/

# --- 2) (re)stage hooks + imp shim from the repo (source of truth) ---
$SUDO cp -a "$SRC/deploy/forge/build-hook.sh" "$SRC/deploy/forge/publish-hook.sh" /opt/forge-agent/
$SUDO chmod +x /opt/forge-agent/forge-agent /opt/forge-agent/*.sh
# imp shim (Python 3.12 removed it; xcb_proto/py-compile needs it for the Linux Qt depends build)
if ! python3 -c 'import imp' >/dev/null 2>&1; then
  STDLIB=$(python3 -c 'import sysconfig;print(sysconfig.get_path("stdlib"))')
  $SUDO cp "$SRC/deploy/forge/imp_shim.py" "$STDLIB/imp.py"
fi

# --- 3) agent.env ---
$SUDO tee "$ROOT/agent.env" >/dev/null <<EOF
FORGE_PORTAL_URL=${FORGE_PORTAL_URL}
FORGE_AGENT_ID=${FORGE_AGENT_ID}
FORGE_AGENT_SECRET=${FORGE_AGENT_SECRET}
FORGE_ARTIFACT_SIGNING_KEY=${FORGE_ARTIFACT_SIGNING_KEY:-}
FORGE_BASES=${ROOT}/bases
FORGE_WORK=${ROOT}/work
FORGE_BUILD_HOOK=/opt/forge-agent/build-hook.sh
FORGE_PUBLISH_HOOK=/opt/forge-agent/publish-hook.sh
FORGE_CORES=${SLOTS}
FORGE_RAM_GB=${RAM_GB}
FORGE_JOB_SLOTS=${SLOTS}
EOF
$SUDO chmod 600 "$ROOT/agent.env"; $SUDO chown -R ubuntu:ubuntu "$ROOT" /opt/forge-agent

# --- 4) systemd unit ---
$SUDO tee /etc/systemd/system/forge-agent.service >/dev/null <<UNIT
[Unit]
Description=Forge build agent
After=network-online.target docker.service
Wants=network-online.target
[Service]
Type=simple
User=ubuntu
EnvironmentFile=${ROOT}/agent.env
ExecStart=/opt/forge-agent/forge-agent
Restart=on-failure
RestartSec=5
[Install]
WantedBy=multi-user.target
UNIT
$SUDO systemctl daemon-reload
$SUDO systemctl enable --now forge-agent
sleep 3
log "forge-agent: $($SUDO systemctl is-active forge-agent)"
