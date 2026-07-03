#!/usr/bin/env bash
# Provision the Canada build/test box (Hyperstack, Ubuntu 24.04, 28c/56GB, RTX6000) with
# everything needed to generate + compile + regtest the coin daemons and run GPU scheme tests:
#   base C++ build toolchain, Docker (+ nvidia-container-toolkit), .NET 10 SDK, NVIDIA driver.
# Idempotent and non-fatal per step (logs a marker for each). Does NOT clone/build anything.
#
# Run detached:  nohup bash box-setup-canada.sh >~/provision.boot 2>&1 &
# Watch:         tail -f ~/provision.log
set -uo pipefail
export DEBIAN_FRONTEND=noninteractive
LOG="$HOME/provision.log"
exec > >(tee -a "$LOG") 2>&1
echo "=== PROVISION START $(date -u +%FT%TZ) on $(hostname) ==="

step(){ echo; echo "### $* $(date -u +%T)"; }

# ---- 1. base + C++ build dependencies (required set) -----------------------------------------
step "apt update + base toolchain"
sudo apt-get update -qq
sudo apt-get install -y -qq \
  build-essential libtool autotools-dev automake autoconf pkg-config bsdmainutils \
  cmake ninja-build ccache git curl wget ca-certificates gnupg lsb-release jq unzip \
  python3 python3-pip \
  libssl-dev libevent-dev libboost-all-dev libgmp-dev libsodium-dev \
  libsqlite3-dev libzmq3-dev libnatpmp-dev libqrencode-dev \
  && echo "## BASE_DEPS_OK" || echo "## BASE_DEPS_FAIL"

# Optional/old-toolchain libs that may not exist on 24.04 (PIVX/Raven build in a container anyway).
step "optional libs (best-effort)"
sudo apt-get install -y -qq libminiupnpc-dev libdb5.3++-dev 2>/dev/null || echo "  (some optional libs unavailable on 24.04  -  handled by the ubuntu:20.04 container path)"

# ---- 2. Docker CE + compose --------------------------------------------------------------------
step "Docker CE"
if ! command -v docker >/dev/null 2>&1; then
  sudo install -m 0755 -d /etc/apt/keyrings
  curl -fsSL https://download.docker.com/linux/ubuntu/gpg | sudo gpg --dearmor -o /etc/apt/keyrings/docker.gpg
  sudo chmod a+r /etc/apt/keyrings/docker.gpg
  echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.gpg] https://download.docker.com/linux/ubuntu $(. /etc/os-release; echo "$VERSION_CODENAME") stable" \
    | sudo tee /etc/apt/sources.list.d/docker.list >/dev/null
  sudo apt-get update -qq
  sudo apt-get install -y -qq docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
fi
sudo usermod -aG docker ubuntu || true
sudo systemctl enable --now docker
docker --version && echo "## DOCKER_OK" || echo "## DOCKER_FAIL"

# Pre-pull the old-toolchain build image used by the PIVX/Raven/Myriad path.
step "pre-pull ubuntu:20.04 (old-toolchain container)"
sudo docker pull ubuntu:20.04 >/dev/null 2>&1 && echo "  ubuntu:20.04 cached" || echo "  pull deferred"

# ---- 3. NVIDIA driver + container toolkit ------------------------------------------------------
step "NVIDIA driver"
sudo apt-get install -y -qq ubuntu-drivers-common
if ! command -v nvidia-smi >/dev/null 2>&1; then
  sudo ubuntu-drivers install 2>/dev/null || sudo apt-get install -y -qq nvidia-driver-550-server || sudo apt-get install -y -qq nvidia-driver-550
fi
sudo modprobe nvidia 2>/dev/null || true
nvidia-smi >/dev/null 2>&1 && { echo "## NVIDIA_DRIVER_OK"; nvidia-smi --query-gpu=name,driver_version,memory.total --format=csv,noheader; } \
  || echo "## NVIDIA_DRIVER_PENDING_REBOOT (kernel module not loaded yet  -  reboot required)"

step "nvidia-container-toolkit"
curl -fsSL https://nvidia.github.io/libnvidia-container/gpgkey | sudo gpg --dearmor -o /usr/share/keyrings/nvidia-container-toolkit-keyring.gpg 2>/dev/null
curl -fsSL https://nvidia.github.io/libnvidia-container/stable/deb/nvidia-container-toolkit.list \
  | sed 's#deb https://#deb [signed-by=/usr/share/keyrings/nvidia-container-toolkit-keyring.gpg] https://#g' \
  | sudo tee /etc/apt/sources.list.d/nvidia-container-toolkit.list >/dev/null
sudo apt-get update -qq
sudo apt-get install -y -qq nvidia-container-toolkit \
  && { sudo nvidia-ctk runtime configure --runtime=docker; sudo systemctl restart docker; echo "## NVIDIA_TOOLKIT_OK"; } \
  || echo "## NVIDIA_TOOLKIT_FAIL"

# ---- 4. .NET 10 SDK (to ~/.dotnet, matching box-build-queue.sh) --------------------------------
step ".NET 10 SDK"
if [ ! -x "$HOME/.dotnet/dotnet" ]; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet" >/dev/null 2>&1
fi
grep -q '.dotnet' "$HOME/.bashrc" 2>/dev/null || echo 'export PATH="$HOME/.dotnet:$HOME/.cargo/bin:$PATH"' >> "$HOME/.bashrc"
"$HOME/.dotnet/dotnet" --version >/dev/null 2>&1 && { echo "## DOTNET_OK"; "$HOME/.dotnet/dotnet" --version; } || echo "## DOTNET_FAIL"

# ---- 5. ccache ---------------------------------------------------------------------------------
step "ccache config"
ccache -M 25G >/dev/null 2>&1 || true

# ---- 6. Slack build notifications --------------------------------------------------------------
# Reusable helper any build script can call: `slack-notify "#chan" "text"`. The TOKEN is read from
# the provision-time environment (SLACK_TOKEN) and persisted to ~/.forge-env (chmod 600)  -  it is
# NEVER stored in this committed script. Export SLACK_TOKEN before running setup to enable posting.
step "slack notifications"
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
  echo "## SLACK_OK (token persisted to ~/.forge-env)"
else
  echo "## SLACK_DISABLED (SLACK_TOKEN not in provision env  -  helper installed; export it and re-run to enable)"
fi

echo
echo "=== PROVISION COMPLETE $(date -u +%FT%TZ) ==="
echo "## PROVISION_DONE"
