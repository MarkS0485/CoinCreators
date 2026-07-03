# E2EProbe  -  cloud build-farm end-to-end validation

One-shot harness that proves the single unverified leg of the Foundry.Core cloud build farm:

> a **real Hyperstack box boots**, its `forge-agent` **dials this portal over WSS**, completes the
> **HMAC Hello**, and **registers**  -  trusting a DEV self-signed cert installed on the box in advance.

It stands up the **real** Foundry.Core services (no re-implementation): `ForgeChannelEndpoint`
(the actual WSS `/forge/agent` handler), `ForgeAgentRegistry`, `CloudAgentSecretStore`,
`HyperstackProvisioner`, and `ArtifactEndpoint`/`ArtifactUrlSigner`. It ProjectReferences
`Foundry.Core`, so it inherits the same `FORGE_LIB` compilation  -  the live HMAC/Hello path, not the
`503` stub.

## What it does (auto-provisions ONE box, ~$0.35/hr, then auto-deletes it)

1. Starts the portal on `https://0.0.0.0:<PORT>` (Kestrel + `portal.pfx`).
2. Mints a per-box 32-byte HMAC secret and registers it in the dynamic secret store; agent id is
   `forge-e2e-<8hex>` derived from the seed arg.
3. Mints a short-lived signed URL for the published `forge-agent` artifact.
4. Builds a **slim** cloud-init that: installs `portal-ca.crt` into the system trust store and runs
   `update-ca-certificates`; curls the signed agent binary to `/var/forge/forge-agent`; writes a
   `0600` `/var/forge/agent.env` (`FORGE_PORTAL_URL=wss://<PUBLIC_IP>:<PORT>/forge/agent`,
   `FORGE_AGENT_SECRET`, `FORGE_AGENT_ID`, `FORGE_BASES`, `FORGE_WORK`); runs the agent with `nohup`.
   **No docker, no base clone**  -  it only validates connect + Hello.
5. Provisions **one** `n1-cpu-small` box in `NORWAY-1` with `assign_floating_ip=true` for guaranteed
   egress, and prints the box id immediately.
6. Polls the registry every ~5s for up to ~15 min for `forge-e2e-...` to appear as a LIVE connection
   (Hello succeeded), logging box status transitions.
7. **Always** (success, timeout, exception, Ctrl-C): deletes the box  -  retrying while the provider
   reports it not-yet-deletable (still BUILD) for up to 5 min  -  then invalidates the per-box secret.
   Prints `TEARDOWN: box <id> deleted`, or a clear warning with the id if deletion could not be
   confirmed so you can delete it manually.

Exit code: `0` on success, non-zero on timeout/failure.

## Run steps (the OPERATOR runs this  -  it provisions a real paid box)

```powershell
# 1. Generate the DEV cert (SAN includes your public/DMZ IP, 127.0.0.1, localhost).
.\tools\gen-dev-cert.ps1                       # default IP 86.141.178.213, pfx password 'forge-dev'
#   -> tools\dev-certs\portal.pfx + portal-ca.crt   (gitignored)

# 2. Publish the self-contained linux-x64 forge-agent the box will fetch.
.\tools\publish-agent.ps1
#   -> src\Foundry.Core\App_Data\artifacts\forge-agent\forge-agent

# 3. Set the required env vars (current PowerShell session).
$env:HYPERSTACK_API_KEY        = "<your Hyperstack API key>"
$env:FORGE_ARTIFACT_SIGNING_KEY = [Convert]::ToBase64String((1..32 | % { Get-Random -Max 256 }))
#   (if FORGE_ARTIFACT_SIGNING_KEY is unset the probe generates an ephemeral one for the run)

# 4. Open the Windows firewall for the portal port so the box can reach WSS + artifacts.
New-NetFirewallRule -DisplayName "Foundry E2E 8443" -Direction Inbound -Action Allow `
    -Protocol TCP -LocalPort 8443

# 5. Run it. (Provisions ONE box, waits for the Hello, then auto-deletes the box.)
dotnet run --project tools/E2EProbe
```

If your portal port is reachable only via a DMZ/port-forward, ensure `8443/tcp` forwards to this
machine and that `PUBLIC_IP` matches the cert SAN.

## Config (env vars; sensible defaults)

| Var | Default | Notes |
|---|---|---|
| `HYPERSTACK_API_KEY` |  -  | **Required.** Read by the real provisioner; never logged. |
| `FORGE_ARTIFACT_SIGNING_KEY` | generated | Base64/raw >=32 bytes; signs the agent URL. |
| `PORT` | `8443` | Kestrel HTTPS port. |
| `PUBLIC_IP` | `86.141.178.213` | Must match a cert SAN; used in the WSS + artifact URLs. |
| `FLAVOR` | `n1-cpu-small` | Always-in-stock CPU-only flavour (~$0.35/hr). |
| `REGION` | `NORWAY-1` | Drives the per-region env/key. |
| `HYPERSTACK_ENV` / `HYPERSTACK_KEY` | `default-NORWAY-1` / `Norway` | Region defaults. |
| `HYPERSTACK_IMAGE` | `Ubuntu Server 24.04 LTS R570 CUDA 12.8 with Docker` | OS image. |
| `PORTAL_PFX` / `PORTAL_PFX_PASSWORD` | `tools/dev-certs/portal.pfx` / `forge-dev` | Kestrel cert. |
| `PORTAL_CA_PEM` | `tools/dev-certs/portal-ca.crt` | Embedded into the box's cloud-init. |
| `ARTIFACTS_DIR` | `src/Foundry.Core/App_Data/artifacts` | Where the published agent lives. |

A seed can be passed as the first arg (`dotnet run --project tools/E2EProbe -- mySeed`) to make the
agent id deterministic.

## Cost & safety

- Provisions exactly **one** box and tears it down in a `finally` block  -  even on Ctrl-C or an
  exception. The provider bills by the hour, so a single run is roughly one hour minimum (~$0.35).
- If you ever see `TEARDOWN WARNING`, delete the named box in the Hyperstack console immediately.
- Uses a throwaway probe DB (`tools/dev-certs/e2e-probe.db`) and its own DataProtection key ring,
  so it never disturbs the app's `foundry.db`.
