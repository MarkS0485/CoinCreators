# Forge command channel  -  portal <-> build agent

Forge runs on powerful build hardware (`Forge.Agent`); the portal (`Foundry.Core`) runs elsewhere. The
agent **dials out** to the portal over **WSS** (so the box needs no inbound ports), authenticates every
frame with a **shared-secret HMAC envelope**, and serves a **closed set of typed jobs**. The wire never
carries a shell command. This doc is the contract the **portal side** implements; the agent side is in
`src/Forge.Agent` + `src/Forge.Protocol`.

## Connection
- The agent opens a client WebSocket to `FORGE_PORTAL_URL` (must be `wss://`). One agent -> one portal.
- Reconnects with capped exponential backoff. The portal must tolerate reconnects and identify an agent
  by the `Hello` frame (not by socket identity).
- The portal endpoint authenticates the connection by validating the **first frame** (`Hello`) HMAC
  before accepting jobs; reject the socket on a bad MAC.

## Framing
Every message is a UTF-8 JSON `SignedEnvelope` text frame:
```json
{ "kind": "Job", "payload": "<json string>", "nonce": "<base64>", "timestampUnix": 1733900000, "hmac": "<base64>" }
```
- `hmac` = base64(HMAC-SHA256(secret, "<int kind>\n<timestampUnix>\n<nonce>\n<payload>")). Constant-time compare.
- **Replay guard:** reject if `|now - timestampUnix| > 300s` or the `nonce` was seen within the window.
- `payload` is the JSON of the frame body, by `kind`:
  | kind | direction | body |
  |---|---|---|
  | `Hello` | agent -> portal | `{ "agentId", "verbs": [...] }` |
  | `Job` | portal -> agent | `JobRequest` |
  | `Log` | agent -> portal | `LogFrame` (streamed) |
  | `Result` | agent -> portal | `JobResult` (terminal) |

## Jobs (the only verbs)
`JobRequest`: `{ jobId, verb, recipeJson?, baseId?, baseRef?, previousBaseRef?, coinId?, publishJson? }`

| verb | does | key fields |
|---|---|---|
| `Status` | health/capacity |  -  |
| `Patchset` | generate + emit patch | `recipeJson`, `baseId` |
| `Build` | generate (+ compile hook) | `recipeJson`, `baseId`, `baseRef?` |
| `Update` | re-derive against newer upstream | `recipeJson`, `baseId`, `baseRef?`, `previousBaseRef?` |
| `Publish` | push source+wallets to the coin repo | `coinId`, `publishJson` (target repo/access) |

- `jobId` must be a filesystem-safe slug (no `..`, no invalid chars)  -  the agent uses it as the output
  dir under its work root and rejects unsafe ids.
- `baseId` is a base key (e.g. `bitcoin`); the agent resolves it to an on-disk tree it already has.
  **The portal owns "resolve latest upstream"** (pin/clone the newer tag) and tells the agent which base
  is current  -  the agent does not fetch from the wire.

## Results
`JobResult`: `{ jobId, status, exitCode, message?, patch? }`  -  `status`
`ok | updated | uptodate | blocked-on-upstream | failed`. For `Update`, `blocked-on-upstream` (exit 3)
means upstream moved/removed an anchor -> the portal records it and waits. `Log` frames stream stdout/
stderr/status lines as work proceeds.

## Security requirements (portal side)
- **TLS is mandatory** (`wss://`); the agent refuses anything else.
- The shared secret is >= 32 bytes, provisioned out-of-band (env/secret store)  -  never in a repo, never
  on a command line, never logged.
- Treat the agent as a privileged actor: scope what verbs/coins each agent secret may drive; rotate
  secrets; one secret per agent. The portal must validate every outbound `JobRequest` it signs
  (recipe schema, base id allow-list)  -  defence in depth alongside the agent's own validation.
- The agent compiles/publishes only via **operator-configured hook scripts** (`FORGE_BUILD_HOOK`,
  `FORGE_PUBLISH_HOOK`); the portal cannot point the agent at an arbitrary script.

## How `UpdateCodeSource(orderId)` uses this
1. Portal resolves the order -> recipe + base id + latest upstream ref + target repo.
2. Portal signs an `Update` (or `Build`) `JobRequest` and sends it over the agent's socket.
3. Portal streams `Log` frames to the admin console; on `Result`:
   - `updated`/`uptodate` -> send a `Publish` job (or run the portal's existing publish step) to push the
     regenerated source + emitted patch + compiled wallets to `USERNAME-COINNAME`.
   - `blocked-on-upstream` -> record status, retry when upstream/the generator moves.
