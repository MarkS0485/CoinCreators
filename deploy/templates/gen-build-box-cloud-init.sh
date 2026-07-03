#!/usr/bin/env bash
# =============================================================================
# Regenerate build-box.cloud-init.yaml by EMBEDDING the current source-of-truth
# scripts (deploy/server-setup.sh + the forge hooks + imp shim). The build-box
# cloud-init is loaded RAW by the orchestrator (no repo clone, no token), so it
# must carry these inline  -  and they MUST stay in sync. Run this whenever any of
# the embedded scripts change:   bash deploy/templates/gen-build-box-cloud-init.sh
# =============================================================================
set -euo pipefail
cd "$(dirname "$0")/../.."                      # repo root
OUT=deploy/templates/build-box.cloud-init.yaml
indent() { sed 's/^/      /'; }                 # 6-space indent under `content: |`

{
cat <<'HEADER'
#cloud-config
# ROLE: build-box. Brings a bare GPU box up as a Foundry coin-build AGENT host: installs the .NET 10 SDK,
# the full host build toolchain + Docker + the coin-build:focal2 autotools image (via the embedded
# server-setup.sh), and stages the forge build/publish hooks + the Python `imp` shim. The forge-agent
# BINARY + per-box agent.env (secret, portal URL, FORGE_CORES==slots) are delivered by deploy-agent.sh
# AFTER boot (see deploy/forge/deploy-agent.sh)  -  this file makes the box build-capable, not agent-running.
#
# GENERATED FILE  -  do not edit by hand. Regenerate: bash deploy/templates/gen-build-box-cloud-init.sh
package_update: true
packages:
  - git
  - curl
  - ca-certificates
write_files:
  - path: /home/ubuntu/server-setup.sh
    permissions: '0755'
    owner: ubuntu:ubuntu
    content: |
HEADER
indent < deploy/server-setup.sh

cat <<'HOOK1'
  - path: /opt/forge-agent/build-hook.sh
    permissions: '0755'
    content: |
HOOK1
indent < deploy/forge/build-hook.sh

cat <<'HOOK2'
  - path: /opt/forge-agent/publish-hook.sh
    permissions: '0755'
    content: |
HOOK2
indent < deploy/forge/publish-hook.sh

cat <<'SEED'
  - path: /opt/forge-agent/seed-bases.sh
    permissions: '0755'
    content: |
SEED
indent < deploy/forge/seed-bases.sh

cat <<'FOOTER'
runcmd:
  - [ bash, -lc, "curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh && bash /tmp/dotnet-install.sh --channel 10.0 --install-dir /usr/share/dotnet && ln -sf /usr/share/dotnet/dotnet /usr/local/bin/dotnet" ]
  - [ bash, -lc, "sudo bash /home/ubuntu/server-setup.sh >> /var/log/build-box-setup.log 2>&1 && echo 'build-box ready' >> /var/log/build-box-setup.log" ]
  # Pre-seed the 22 base source trees so the box is build-ready on boot (the agent's BaseTreeResolver only
  # reads on-disk trees  -  without this every dispatched job fails "base tree not found"). Idempotent.
  - [ bash, -lc, "sudo -u ubuntu mkdir -p /home/ubuntu/forge/bases && sudo -u ubuntu bash /opt/forge-agent/seed-bases.sh /home/ubuntu/forge/bases >> /var/log/build-box-setup.log 2>&1 && echo 'bases seeded' >> /var/log/build-box-setup.log" ]
final_message: "build-box cloud-init finished: .NET 10 + full toolchain + coin-build:focal2 + forge hooks + 22 base trees. Run deploy-agent.sh to start the agent. Log: /var/log/build-box-setup.log"
FOOTER
} > "$OUT"

echo "regenerated $OUT ($(wc -l < "$OUT") lines)"
