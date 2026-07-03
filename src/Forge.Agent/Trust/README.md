# Forge.Agent  -  embedded DEV trust anchor

`portal-dev-ca.crt` is a **public, self-signed DEV certificate** for the Foundry.Core
portal's WSS endpoint. It is embedded in the agent assembly so a freshly-provisioned
build box trusts the dev portal's TLS endpoint with **no per-box CA install**.

This is the **public certificate only**  -  it carries no private key, so committing and
embedding it is safe. Nobody but the portal operator holds the matching key.

## What it does

At connect time the agent (see `DevTrust`) accepts the server's TLS certificate when
**either**:

1. the certificate validates against the OS trust store
   (`SslPolicyErrors.None`)  -  the normal/production path, unchanged; **or**
2. the presented certificate's SHA256 thumbprint exactly equals this cert's thumbprint  -
   the dev pin.

The pin **adds** trust for this one specific self-signed cert; it never matches a real
CA-issued certificate, so production TLS validation is not weakened. There is no
"accept any certificate" path.

## Rotating the dev cert

1. Regenerate the cert+key with `Foundry.Core/tools/gen-dev-cert.ps1`
   (writes `tools/dev-certs/portal.pfx` + `portal-ca.crt`; prints the SHA256).
2. Replace this file with the new `portal-ca.crt`.
3. Rebuild / re-publish the agent (`Foundry.Core/tools/publish-agent.ps1`).

To rotate **without recompiling**, set the `FORGE_DEV_CERT_SHA256` environment variable
on the box to the new cert's SHA256 thumbprint (hex, no colons, case-insensitive). When
set it **replaces** the embedded thumbprint for the pin comparison.

## Going to production

Swap the dev portal cert for a real CA-issued certificate. The agent then validates via
path 1 above; the pin simply never fires. The embedded cert can be left in place
harmlessly or removed.

---

# Forge.Agent  -  box-side Slack alerts (`FORGE_SLACK_*`)

The agent has an OPTIONAL box-side Slack sink (`SlackSink`) that surfaces both **failures**
(generation, build, regtest-genesis, timeouts, startup-config aborts, portal-unreachable)
and **successes** (coin generated, daemon built, regtest genesis accepted, agent online).
It routes per concern to the **same channels Foundry.Core uses**, so box-side posts sit
alongside the portal's `JobResult` forwards. Agent posts are prefixed `[forge-agent <id>]`.

**No secret lives in code or config  -  credentials are read from the environment at startup.**
With neither a token nor a webhook set, the sink is a silent no-op (no HTTP), and startup
logs a single line saying Slack is off and which var to set.

## Transports (pick one)

| Env var | Purpose |
|---|---|
| `FORGE_SLACK_TOKEN` | **Preferred.** A Slack Web-API token (`xoxb-...` bot or `xoxp-...` user). Enables true per-channel routing via `chat.postMessage`. Needs scope `chat:write` and `channels:read` (to resolve channel ids); `channels:manage`/`groups:write` only if you let the agent auto-create channels. |
| `FORGE_SLACK_WEBHOOK_URL` | **Fallback.** A single Slack incoming-webhook URL. A webhook is bound to ONE channel, so every concern collapses to it (the per-concern prefix still tells ops which it was). Used only when no token is set. |

## Channel names (default to Foundry's, override only if the operator renamed them)

| Env var | Default | Concern |
|---|---|---|
| `FORGE_SLACK_CHANNEL_FORGE`   | `forge-errors`    | generation / build / regtest **failures** |
| `FORGE_SLACK_CHANNEL_SERVER`  | `server-messages` | **successes** + boot banner (the firehose) |
| `FORGE_SLACK_CHANNEL_SYSTEMS` | `systems-monitor` | startup aborts, portal-unreachable, job timeouts |
| `FORGE_SLACK_CHANNEL_STACK`   | `stack-errors`    | parity with Foundry (rarely used by the agent) |

## Other settings

| Env var | Default | Effect |
|---|---|---|
| `FORGE_SLACK_AUTOCREATE` | unset (off) | When truthy (`1`/`true`/`yes`) the agent creates a missing channel via `conversations.create`. Off by default  -  **Foundry owns channel creation**; the agent only looks channels up. |
| `FORGE_SLACK_API_BASE` | `https://slack.com/api/` | Slack Web-API base. For tests only. |

## Startup validation (fail loud, not silent)

On boot the agent calls `SlackSink.InitializeAsync()`, which:

- with no transport configured  -  logs **"Slack disabled  -  set `FORGE_SLACK_TOKEN` ..."**;
- with the webhook  -  logs that routing is collapsed to the webhook's single channel;
- with a token  -  resolves **every** configured channel to its id up front and prints
  `Slack initialized  -  N/4 channels resolved (...)`. If any channel can't be resolved
  (missing channel or missing bot scope) it logs a **loud `MISSING channels`** error
  naming exactly which ones, so the operator fixes it rather than discovering silent
  drops later. Initialization is best-effort and **never fatal**  -  Slack trouble must
  not stop the agent serving jobs.

## What the build hook must emit for regtest events

The agent can't run a coin's regtest itself  -  that's the operator's build-hook script
(`FORGE_BUILD_HOOK`). To get regtest-genesis events in Slack, have the hook print one
marker line on stdout/stderr after it spins up the freshly-built daemon on `-regtest`:

- `FORGE-REGTEST-OK <genesisHash>` -> posts *"regtest genesis accepted"* to the firehose;
- `FORGE-REGTEST-FAIL <reason>` -> posts *"regtest genesis FAILED"* to `forge-errors`.

Without a marker the agent still reports build success/failure from the hook's exit code.
