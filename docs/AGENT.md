# `forge-agent`  -  build agent operations

`forge-agent` (`src/Forge.Agent`) is the headless Forge build agent. It runs on powerful build
hardware, **dials out** to a portal over WSS, and serves typed jobs (build / update / patchset /
publish / status). It is configured **entirely through environment variables**  -  no secrets ever
appear on the command line.

For the wire protocol (envelope, frames, verbs, lifecycle) see
[COMMAND-CHANNEL.md](COMMAND-CHANNEL.md). This page covers running and securing the agent.

---

## Running

```bash
export FORGE_PORTAL_URL="wss://portal.example.com/agent"
export FORGE_AGENT_SECRET="...(base64 or hex, >=32 bytes)..."
export FORGE_BASES="/srv/forge/bases"
export FORGE_BUILD_HOOK="/srv/forge/hooks/build.sh"
forge-agent
```

On start it prints:

```
forge-agent build-box-1 -> wss://portal.example.com/agent (verbs: build, update, patchset, publish, status)
```

It then connects, sends `Hello`, and serves jobs until the socket closes (reconnecting with capped
exponential backoff) or `Ctrl-C` (clean shutdown). It always returns exit `0` on a clean shutdown;
a configuration error returns `2` before any connection.

---

## Environment variables

| Variable | Purpose | Required | Default |
|----------|---------|----------|---------|
| `FORGE_PORTAL_URL` | Portal endpoint. Must be an absolute `wss://` URL  -  anything else is rejected at startup. | **yes** |  -  |
| `FORGE_AGENT_SECRET` | Shared HMAC key. Base64 **or** hex; decoded to **>= 32 bytes** (256-bit) or startup fails. | **yes** |  -  |
| `FORGE_AGENT_ID` | This agent's id, announced in `Hello`. | no | machine name (`Environment.MachineName`) |
| `FORGE_BASES` | Root directory holding the on-disk base trees (`base-<id>` or `<id>`). | no | the user's home directory |
| `FORGE_WORK` | Scratch root where per-job output directories are created. | no | `<temp>/forge-agent` |
| `FORGE_JOB_TIMEOUT_MIN` | Per-job runtime cap, in minutes. Parsed and **clamped to 1..1440**. | no | `180` |
| `FORGE_BUILD_HOOK` | Operator script that compiles a generated tree. When unset, `Build` jobs generate but do not compile. | no |  -  (compile disabled) |
| `FORGE_PUBLISH_HOOK` | Operator script that publishes a coin's artefacts. When unset, `Publish` jobs fail. | no |  -  (publish disabled) |

The secret is decoded by trying hex first (even length, all hex digits) then base64; either way it
must be at least 32 bytes.

---

## Build & publish hook contract

Hooks are the **only** way the agent runs external commands, and their paths come **exclusively
from the environment**  -  never from the wire. They are launched via `ProcessRunner` with
`UseShellExecute = false` and a **structured argument list** (no shell, so no interpolation or
injection). stdout/stderr are streamed back to the portal as `Log` frames line by line, and the
hook's exit code becomes the job result.

### Build hook (`FORGE_BUILD_HOOK`)

Invoked after a successful `Build` generation, in the agent's work root:

```
$FORGE_BUILD_HOOK  <outputDir>  <algorithm>
```

| argv | Meaning |
|------|---------|
| `$1` `outputDir` | The generated tree (the job's per-job work directory). |
| `$2` `algorithm` | The recipe's `algorithm` id (e.g. `sha256d`, `x11`)  -  lets the hook pick a compile path. |

Exit `0` -> result `ok` `"built"`. Non-zero -> result `failed` with the hook's exit code and message
`build hook exited <code>`.

### Publish hook (`FORGE_PUBLISH_HOOK`)

Invoked for a `Publish` job (which requires `coinId`):

```
$FORGE_PUBLISH_HOOK  <outputDir>  <coinId>  <publishJson>
```

| argv | Meaning |
|------|---------|
| `$1` `outputDir` | The per-job work directory for the coin. |
| `$2` `coinId` | The portal's opaque coin/order id. |
| `$3` `publishJson` | The `publishJson` from the request (target repo + access), or `""`. |

Exit `0` -> `ok` `"published"`. Non-zero -> `failed` with the exit code. If `FORGE_PUBLISH_HOOK` is
unset, the job returns `failed` `"no publish hook configured"`.

A hook process that outlives the per-job timeout is killed **entire process tree** so a runaway
compiler cannot keep running detached.

---

## Base-tree resolution & safe-segment rules

`BaseTreeResolver` maps a wire-supplied `baseId` (e.g. `bitcoin`) to a local directory under
`FORGE_BASES`:

1. The `baseId` (and any `baseRef`) must be a **safe segment**: <= 128 chars, no `..`, not a rooted
   path, and only ASCII letters/digits and `-` `_` `.`. Anything else throws `ArgumentException`.
2. It then looks for, in order, `<root>/base-<baseId>` then `<root>/<baseId>`. The first existing
   directory wins; if neither exists it throws `DirectoryNotFoundException`.

The resolver **only resolves trees already on disk**  -  it never clones or fetches. Pinning and
cloning the right upstream tag is the **portal's** responsibility; the agent will not fetch from
the wire. (`baseRef` is validated but advisory in the default resolver, so a future ref-aware
resolver inherits the traversal guard.)

---

## Work directories & job isolation

Each job runs in its own directory `<FORGE_WORK>/<jobId>`. The `jobId` is wire-controlled, so it is
double-guarded (`JobRunner.JobOut`):

- string check  -  non-empty, <= 128 chars, no `..`, no OS-invalid filename chars, only ASCII
  letters/digits/`-`/`_`;
- canonical-path containment  -  the resolved full path must stay strictly under the canonical work
  root, else `ArgumentException` ("jobId escapes the work root").

`FORGE_WORK` is created at startup.

---

## Job timeout, reconnect & backoff

- **Per-job timeout:** every job runs under a `CancellationTokenSource` linked to the connection
  token, cancelled after `FORGE_JOB_TIMEOUT_MIN` (clamped 1..1440). A timed-out job returns
  `failed` exit `124` and the agent stays up; the timeout is distinguished from a process-wide
  shutdown so `Ctrl-C` is not mistaken for a timeout.
- **Reconnect/backoff:** on any disconnect the agent reconnects with capped exponential backoff
  `1s -> 2s -> 4s -> ... -> 60s`, resetting to `1s` after a clean connection. Connection errors
  (`WebSocketException`/`IOException`/`HttpRequestException`) are logged and retried.

---

## Security posture

The agent is a privileged actor (it can compile and publish on the build box). Its controls:

1. **No shell from the wire.** The verb set is a fixed C# enum (`JobVerb`); a peer can only request
   `build`/`update`/`patchset`/`publish`/`status`, never "run this string". External execution is
   limited to the two operator-configured hook scripts, launched with a structured argv (no shell).
2. **Every frame authenticated + fresh.** HMAC-SHA256 over length-prefixed canonical bytes,
   constant-time compared, plus a +/-300s replay window with nonce de-duplication and a saturation
   cap. Failing frames are dropped silently with a throttled local counter.
3. **TLS mandatory.** Non-`wss://` portal URLs are rejected at startup.
4. **Secret hygiene.** The shared secret is >= 32 bytes, provided out-of-band via the environment  -
   never on a command line, never in a repo, never logged. Use one secret per agent and rotate it.
5. **Path-traversal guards.** Both `jobId` (work dir) and `baseId`/`baseRef` (base resolution) are
   slug-validated and containment-checked; the patch applier independently contains every write
   under its target root.
6. **Bounded resources.** 16 MiB inbound frame cap, 1,000,000-nonce replay cap, per-job timeout,
   sequential job processing  -  an authenticated flood degrades to rejection, not exhaustion.

Defence in depth: a portal **must also** validate every `JobRequest` it signs (recipe schema, base
id allow-list, per-agent verb/coin scoping)  -  the agent's guards are the last line, not the only
one. See the portal-side requirements in [`docs/design/command-channel.md`](design/command-channel.md).
