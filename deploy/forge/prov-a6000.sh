#!/usr/bin/env bash
# prov-a6000.sh  -  provision a freshly-grabbed Canada A6000 (or any GPU box) as a Forge build agent.
#
# Runs ON box1 (the portal): box1 holds the canada SSH key, the coin-build:focal image, and the secrets.
# Usage:  bash prov-a6000.sh <public-ip> <agent-id>
#
# IMPORTANT (the lesson from 2026-06-13): deploy EVERY prerequisite and VERIFY it BEFORE starting the
# agent. A bare agent connects and then fails every dispatched job  -  "base tree not found"  -  which drains
# the whole queue into Failed. Order here is deliberate: docker -> image -> bases -> cert+env -> agent LAST,
# with hard gates that abort if the image or bases are missing. The systemd unit also self-heals via
# ExecStartPre (re-seeds bases) so a reboot or manual restart can never bring up a base-less agent.
set -euo pipefail

set -a; . /home/ubuntu/foundry/foundry.env; set +a
A6IP="${1:?usage: prov-a6000.sh <ip> <agent-id>}"
AID="${2:?usage: prov-a6000.sh <ip> <agent-id>}"
A6="ubuntu@$A6IP"
CK=/home/ubuntu/foundry/keys/canada
SEED=/home/ubuntu/seed-bases.sh          # canonical seed-bases.sh staged on box1
IMG=coin-build:focal
SCP="scp -i $CK -o StrictHostKeyChecking=accept-new -o BatchMode=yes -o ConnectTimeout=20"
RSH="ssh -i $CK -o StrictHostKeyChecking=accept-new -o BatchMode=yes -o ConnectTimeout=30"

say(){ echo "[prov $AID@$A6IP] $*"; }

say "0/6 wait for SSH..."
for i in $(seq 1 60); do $RSH "$A6" true 2>/dev/null && break; sleep 5;
  [ "$i" = 60 ] && { say "SSH never came up"; exit 1; }; done

say "1/6 ensure docker..."
$RSH "$A6" 'command -v docker >/dev/null || { sudo apt-get update -qq && sudo DEBIAN_FRONTEND=noninteractive apt-get install -y -qq docker.io; }
sudo systemctl enable --now docker; sudo usermod -aG docker ubuntu 2>/dev/null || true'

say "2/6 ship build image $IMG (skip if already present)..."
if $RSH "$A6" "docker image inspect $IMG >/dev/null 2>&1"; then say "  image already present"; else
  docker save "$IMG" | gzip -1 | $RSH "$A6" 'gunzip | docker load'
fi

say "3/6 seed base trees (so the agent never starts base-less)..."
$SCP "$SEED" "$A6":/home/ubuntu/seed-bases.sh
$RSH "$A6" 'chmod +x /home/ubuntu/seed-bases.sh; mkdir -p /home/ubuntu/forge/bases
bash /home/ubuntu/seed-bases.sh /home/ubuntu/forge/bases'

say "4/6 write agent.env (secrets + LIVE portal cert thumbprint)..."
THUMB=$(echo | openssl s_client -connect 127.0.0.1:5443 2>/dev/null | openssl x509 -noout -fingerprint -sha256 | sed 's/.*=//; s/://g')
[ -n "$THUMB" ] || { say "could not read portal cert thumbprint"; exit 1; }
cat > /tmp/agent-$AID.env <<ENV
FORGE_PORTAL_URL=wss://149.36.0.207:5443/forge/agent
FORGE_AGENT_ID=$AID
FORGE_AGENT_SECRET=${FORGE_A6000_SECRET}
FORGE_ARTIFACT_SIGNING_KEY=${FORGE_ARTIFACT_SIGNING_KEY}
FORGE_DEV_CERT_SHA256=$THUMB
FORGE_BASES=/home/ubuntu/forge/bases
FORGE_WORK=/home/ubuntu/forge/work
FORGE_BUILD_HOOK=/opt/forge-agent/build-hook.sh
FORGE_PUBLISH_HOOK=/opt/forge-agent/publish-hook.sh
FORGE_CORES=3
FORGE_RAM_GB=58
FORGE_JOB_SLOTS=3
ENV

say "5/6 install agent binaries + systemd unit (NOT started yet)..."
$SCP /tmp/a6000-agent.tgz "$A6":/tmp/a6000-agent.tgz
$SCP /tmp/agent-$AID.env "$A6":/tmp/agent.env
$SCP "$SEED" "$A6":/tmp/seed-bases.sh
$RSH "$A6" 'set -e
sudo mkdir -p /opt/forge-agent /home/ubuntu/forge/work /home/ubuntu/forge/bases /home/ubuntu/forge/depends-sources /home/ubuntu/forge/depends-cache
sudo tar -xzf /tmp/a6000-agent.tgz -C /opt/forge-agent
sudo cp /tmp/seed-bases.sh /opt/forge-agent/seed-bases.sh
sudo chmod +x /opt/forge-agent/forge-agent /opt/forge-agent/build-hook.sh /opt/forge-agent/publish-hook.sh /opt/forge-agent/seed-bases.sh
python3 -c "import imp" 2>/dev/null || sudo cp /opt/forge-agent/imp_shim.py "$(python3 -c "import sysconfig;print(sysconfig.get_path(\"stdlib\"))")/imp.py"
sudo mv /tmp/agent.env /home/ubuntu/forge/agent.env; sudo chmod 600 /home/ubuntu/forge/agent.env
sudo chown -R ubuntu:ubuntu /home/ubuntu/forge /opt/forge-agent
sudo tee /etc/systemd/system/forge-agent.service >/dev/null <<UNIT
[Unit]
Description=Forge build agent
After=network-online.target docker.service
Wants=network-online.target
[Service]
Type=simple
User=ubuntu
EnvironmentFile=/home/ubuntu/forge/agent.env
# Self-init: guarantee base trees exist before the agent accepts jobs. Idempotent (skips seeded bases),
# so a reboot/restart can never bring up a base-less agent that would fail every dispatch.
ExecStartPre=/opt/forge-agent/seed-bases.sh /home/ubuntu/forge/bases
ExecStart=/opt/forge-agent/forge-agent
Restart=on-failure
RestartSec=5
[Install]
WantedBy=multi-user.target
UNIT
sudo systemctl daemon-reload'

say "6/6 GATE: verify prereqs, THEN start the agent..."
$RSH "$A6" 'set -e
docker image inspect '"$IMG"' >/dev/null 2>&1 && echo "  ok image" || { echo "  ABORT: build image missing"; exit 1; }
n=$(ls /home/ubuntu/forge/bases 2>/dev/null | wc -l)
[ "$n" -ge 20 ] && echo "  ok bases ($n)" || { echo "  ABORT: only $n base trees"; exit 1; }
sudo systemctl enable --now forge-agent; sleep 6
echo "  agent=$(systemctl is-active forge-agent)"
journalctl -u forge-agent -n 10 --no-pager | grep -c "connection error" | xargs echo "  connErrs(recent):"'
say "DONE  -  agent provisioned with prereqs verified."
