# Hyperstack deployment templates  -  CoinGenerators build fleet

Reusable, version-controlled templates for bringing up the GPU build fleet on
Hyperstack (NexGen Cloud). Source of truth: **`machines.yaml`** (the hardware/role
matrix) + the cloud-init(s) here. No secrets live in this folder.

## Files
| File | What |
|------|------|
| `machines.yaml` | The deployment matrix: A4000 / A6000 / A6000-spot hardware (every flavour incl. spot, region, env, key, image, price) x roles (build-node / agent), firewall, and the standard 2-box fleet. |
| `build-node.cloud-init.yaml` | Role = **build-node** (portal + local coin compiler). Self-deploys the website from the **current** repo `MarkS0485/CoinCreators`. `__REPLACE_*__` secrets are injected from env at deploy time  -  never committed. |
| (agent) | Role = **agent** has no static YAML: the portal generates it per-box via `Services/Build/Cloud/CloudInitBuilder.cs` with runtime-minted signed artifact URLs + a per-box HMAC secret. See "Build farm" below. |

## Provisioning (the grabber)
`D:\_work\hs_watch.py` polls flavour stock every 2s and creates the moment it's
available (stock is contended). Box 1 gets `build-node.cloud-init.yaml` (secrets
injected from env) and opens 22 + 5000 to the operator IP; box 2 is the agent.
```
python D:\_work\hs_watch.py 1     # grab box 1 (build-node), then notify
python D:\_work\hs_watch.py 2     # reach 2 total (adds box 2 = agent)
```

## Saved Hyperstack profiles (one-click in the console)
Created in the account (hardware templates  -  no embedded cloud-init, see gotchas):
| id | name | flavor / region | firewall |
|----|------|-----------------|----------|
| 1351 | `cg-a4000-build-node` | n3-RTX-A4000x1 / NORWAY-1 ($0.15/gpu/hr) | 22 + 5000 |
| 1352 | `cg-a6000-build-node` | n3-RTX-A6000x1 / CANADA-1 ($0.50/gpu/hr) | 22 + 5000 |
| 1353 | `cg-a6000-spot-agent` | n3-RTX-A6000x1-spot / CANADA-1 ($0.40/gpu/hr) | 22 |

Image on all: `Ubuntu Server 24.04 LTS R570 CUDA 12.8 with Docker` (latest Ubuntu +
NVIDIA R570 + CUDA 12.8 + Docker). Recreate with `D:\_work\save_profiles.py`.

## API gotchas (learned the hard way  -  the docs are good, use them)
- **Cloudflare WAF blocks the default `Python-urllib` User-Agent on writes** -> HTTP
  `403 / error code: 1010`. GETs slip through, **POST/DELETE do not**. Always send a
  browser UA (`User-Agent: Mozilla/5.0`). Both `hs_watch.py` and `save_profiles.py` do.
- **Profiles schema stringifies nested/scalar fields**: `count`, `assign_floating_ip`,
  `labels`, and `security_rules` must be **JSON strings**, not native int/bool/array.
- `description` has a short length cap.
- Auth header is `api_key: <key>` (not `Authorization`). Base `https://infrahub-api.nexgencloud.com/v1/`.

## Build farm (box 2 = remote agent -> box 1)
The agent box is **provisioned by the portal**, not hand-rolled:
1. Configure box 1 (the portal): `Hyperstack:Enabled=true`, `Hyperstack:PortalWssUrl`
   (wss to box 1), `Hyperstack:PortalPublicBaseUrl` (https://box1:5000), and
   `FORGE_ARTIFACT_SIGNING_KEY` (>=32 bytes  -  currently unset).
2. Publish the agent binary to the portal's artifact dir: `tools/publish-agent.ps1`
   -> `App_Data/artifacts/forge-agent`.
3. The portal's `FarmScaler` / `BuildBoxProvisioner` then creates agent boxes via
   `HyperstackProvisioner`, minting short-lived signed URLs the box uses to fetch the
   agent + base bundle (`CloudInitBuilder`). The agent dials `FORGE_PORTAL_URL` and
   authenticates with its per-box HMAC secret.

Spot (`a6000-spot`) is reclaimable-without-notice -> only ever the **agent / testing**,
never the portal or an unresumable in-flight compile.
