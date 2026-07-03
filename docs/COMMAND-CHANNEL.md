# Command channel  -  WebSocket protocol reference

The Forge command channel is the wire protocol between a **portal** (the customer-facing service
that takes coin orders) and a **build agent** (`forge-agent`) running on powerful build hardware.
The agent **dials out** to the portal over WSS  -  the build box needs **no inbound ports**  -  then
serves a **closed set of typed jobs**. The wire never carries a shell command.

This page is the authoritative protocol reference, derived from `src/Forge.Protocol/*` and
`src/Forge.Agent/*`. It supersedes the original design note
[`docs/design/command-channel.md`](design/command-channel.md), which describes the portal-side
contract at a higher level (and predates the current canonical signing bytes  -  use the wire
formats here). For operating the agent (env vars, hooks, security posture) see [AGENT.md](AGENT.md).

---

## Transport

- **Raw WSS only.** The agent constructs a `ClientWebSocket` to `FORGE_PORTAL_URL` and **rejects**
  any URL whose scheme is not `wss`  -  TLS is mandatory (transport secrecy + server authentication).
- **One agent -> one portal.** Each agent dials a single portal endpoint.
- **Text frames, UTF-8 JSON.** Every WebSocket message is one UTF-8 JSON `SignedEnvelope`.
- **16 MiB cap.** Inbound messages are accumulated until `EndOfMessage`; if the running total
  exceeds `16 * 1024 * 1024` bytes the connection is dropped rather than buffering without bound.
- **Sequential jobs.** A build box runs one heavy compile at a time, so the agent processes jobs
  one at a time. Outbound sends are serialised behind a semaphore.

---

## `SignedEnvelope`  -  the signed wrapper

Every frame is wrapped in a `SignedEnvelope` (`SignedEnvelope.cs`). The HMAC covers the frame
kind, payload, a random nonce, and a unix timestamp, so a frame cannot be altered, replayed, or
forged without the shared secret.

```json
{
  "kind": "Job",
  "payload": "{\"jobId\":\"build-42\",\"verb\":\"Build\",...}",
  "nonce": "qZ3k...(base64 of 16 random bytes)",
  "timestampUnix": 1733900000,
  "hmac": "...(base64 HMAC-SHA256)"
}
```

| Field | Type | Meaning |
|-------|------|---------|
| `kind` | enum string | `Hello` / `Job` / `Log` / `Result` (PascalCase  -  see [JSON rules](#json-serialization-rules)). |
| `payload` | string | The JSON of the inner frame body, as a **string** (double-encoded). |
| `nonce` | string | Base64 of 16 cryptographically-random bytes, unique per message. |
| `timestampUnix` | int64 | Unix seconds when the frame was signed. |
| `hmac` | string | Base64 HMAC-SHA256 over the canonical bytes below. |

### Canonical signing bytes

The HMAC is **not** computed over the JSON text. It is computed over a **length-prefixed binary
serialisation**, so no field separator can be confused with field content (the payload contains
JSON with newlines/quotes):

```
HMAC-SHA256( key,
    int32_LE(kind)              // 4 bytes, the FrameKind enum's integer value
   int64_LE(timestampUnix)     // 8 bytes
   int32_LE(len(nonceUtf8))    // 4 bytes
   nonceUtf8                    // the nonce string's UTF-8 bytes
   int32_LE(len(payloadUtf8))  // 4 bytes
   payloadUtf8                  // the payload string's UTF-8 bytes
)
```

`FrameKind` integer values are `Hello = 0`, `Job = 1`, `Log = 2`, `Result = 3` (declaration order
in `Messages.cs`). The result is base64-encoded into `hmac`.

### Verification

`SignedEnvelope.VerifyMac(key)`:
1. Rejects implausible inputs early: empty nonce, nonce longer than 256 chars, or a payload over
   32 MiB.
2. Recomputes the canonical HMAC and compares with `CryptographicOperations.FixedTimeEquals`
   (**constant-time**  -  no timing oracle). A non-base64 `hmac` fails closed.

`VerifyMac` checks **authenticity only**  -  freshness is the `ReplayGuard`'s job.

---

## `ReplayGuard`  -  freshness

`ReplayGuard` (`SignedEnvelope.cs`) accepts a frame **once** if it is fresh and its nonce is
unseen:

- **Window:** `|now - timestampUnix| > WindowSeconds` is rejected. Default `WindowSeconds = 300`
  (+/-5 minutes of clock skew); configurable via the constructor.
- **Nonce de-dup:** a nonce already seen within the window is rejected (atomic `TryAdd`). Expired
  nonces are swept on a throttled schedule.
- **Saturation cap:** at most `1,000,000` nonces are retained. If the store is full it forces a
  sweep; if still full it **refuses new nonces**  -  an authenticated flood degrades to rejection,
  never to OOM.

---

## Frames

There are four `FrameKind`s (`Messages.cs`). Each carries a typed body in the envelope's `payload`.

| Kind | Direction | Trigger | Body |
|------|-----------|---------|------|
| `Hello` | agent -> portal | Sent once, immediately after connecting. | `{ agentId, verbs[] }` |
| `Job` | portal -> agent | Whenever the portal has work. | `JobRequest` |
| `Log` | agent -> portal | Streamed while a job runs. | `LogFrame` |
| `Result` | agent -> portal | Once, terminal, per job. | `JobResult` |

The agent **only** acts on `Job` frames; it sends `Hello`, `Log`, and `Result`.

### `Hello` (agent -> portal)

```json
{ "agentId": "build-box-1", "verbs": ["build","update","patchset","publish","status"] }
```

| Field | Type | Notes |
|-------|------|-------|
| `agentId` | string | The agent's id (`FORGE_AGENT_ID`, defaults to the machine name). |
| `verbs` | string[] | The agent's capabilities  -  every `JobVerb` **lowercased** (`build`, `update`, `patchset`, `publish`, `status`). |

> Note: the `verbs` array elements are explicitly lowercased, whereas the envelope's `kind` and a
> `JobRequest.verb` are PascalCase enum strings. See [JSON rules](#json-serialization-rules).

### `Job` (portal -> agent)  -  `JobRequest`

```json
{ "jobId": "build-42", "verb": "Build", "recipeJson": "{...}", "baseId": "bitcoin", "baseRef": "v29.1" }
```

| Field | Type | Required | Notes |
|-------|------|----------|-------|
| `jobId` | string | yes | <= 128 chars, filesystem-safe slug (ASCII letters/digits/`-`/`_`), no `..`. Used as the per-job output directory name. |
| `verb` | enum string | yes | One of the five `JobVerb`s (PascalCase). |
| `recipeJson` | string | for Build/Update/Patchset | The full `coincreators-recipe/v1` JSON. |
| `baseId` | string | for Build/Update/Patchset | Base key (e.g. `bitcoin`); resolved to an on-disk tree. |
| `baseRef` | string | no | Explicit upstream ref (tag/commit); advisory in the default resolver. |
| `previousBaseRef` | string | no | For Update: the previous base ref, to distinguish Updated from UpToDate. |
| `coinId` | string | for Publish | Portal-side order/coin id; echoed in logs, opaque to the agent. |
| `publishJson` | string | for Publish | Target repo + access info, JSON-encoded; passed to the publish hook. |

### `Log` (agent -> portal)  -  `LogFrame`

```json
{ "jobId": "build-42", "seq": 17, "stream": "stdout", "text": "Compiling chainparams.cpp" }
```

| Field | Type | Notes |
|-------|------|-------|
| `jobId` | string | The job this line belongs to. |
| `seq` | int64 | Monotonic per-job sequence (assigned via `Interlocked.Increment`). |
| `stream` | string | `"stdout"`, `"stderr"`, or `"status"` (Forge's own progress lines). |
| `text` | string | One line of output. |

### `Result` (agent -> portal)  -  `JobResult`

```json
{ "jobId": "build-42", "status": "ok", "exitCode": 0, "message": "built", "patch": "..." }
```

| Field | Type | Notes |
|-------|------|-------|
| `jobId` | string | The job. |
| `status` | string | `ok` / `updated` / `uptodate` / `blocked-on-upstream` / `failed`. |
| `exitCode` | int | Process/operation exit code (incl. `3` blocked, `124` timeout). |
| `message` | string? | Short human-readable detail (omitted when null). |
| `patch` | string? | Emitted unified patch (Build/Update/Patchset), when produced (omitted when null). |

---

## Job verbs

Five `JobVerb`s (`Messages.cs`), dispatched in `JobRunner.RunAsync`. Each maps to the same engine
the CLI uses. The build/publish hooks are **operator-configured** scripts  -  never taken from the
wire (see [AGENT.md](AGENT.md)).

| Verb | Required fields | Does | Terminal `status` (exit) |
|------|-----------------|------|--------------------------|
| `Status` |  -  | Health/readiness probe. | `ok` (0), message `"ready"`. |
| `Patchset` | `recipeJson`, `baseId` | Generates the coin, returns the unified patch set. | `ok` (0) with `patch`; `failed` (1) on generation error. |
| `Build` | `recipeJson`, `baseId` | Generates the tree; if `FORGE_BUILD_HOOK` is set, runs it to compile. | `ok` (0) `"built"` or `"generated (no compile hook configured)"`; `failed` (hook exit code) if the hook fails; `failed` (1) on generation error. |
| `Update` | `recipeJson`, `baseId` (`previousBaseRef` optional) | Re-derives against the resolved base via `CoinUpdater`. | `updated`/`uptodate` (0), `blocked-on-upstream` (3), `failed` (1). Includes `patch` when producible. |
| `Publish` | `coinId` | Runs `FORGE_PUBLISH_HOOK` to push artefacts. | `ok` (0) `"published"`; `failed` (1) if no hook configured; `failed` (hook exit code) if the hook fails. |

**Hook arguments** (passed structured, never as a shell string):

- Build hook: `[outputDir, algorithm]`
- Publish hook: `[outputDir, coinId, publishJson]`

Any runtime exception in a handler (`IOException`, `FormatException`,
`InvalidOperationException`, `ArgumentException`, `DirectoryNotFoundException`,
`KeyNotFoundException`, `OverflowException`) is caught, logged to `stderr`, and returned as
`failed` (1). A job that exceeds the per-job timeout returns `failed` with exit `124`
("job timed out").

---

## Connection lifecycle

```
 agent                                                     portal
   |                                                          |
   |  WSS connect  (wss:// only; TLS handshake)               |
   |--------------------------------------------------------->|
   |                                                          |
   |  Hello { agentId, verbs[] }   (signed envelope)          |
   |--------------------------------------------------------->|   portal validates Hello HMAC,
   |                                                          |   registers agent by agentId
   |                                                          |
   |                          Job { JobRequest }  (signed)    |
   |<---------------------------------------------------------|
   |  verify HMAC + ReplayGuard + Kind==Job                   |
   |  (any check fails -> drop silently, throttled count)     |
   |  deserialize JobRequest, run with per-job timeout        |
   |                                                          |
   |  Log { seq=1, stream, text }   (signed, streamed)        |
   |--------------------------------------------------------->|
   |  Log { seq=2, ... }                                      |
   |--------------------------------------------------------->|
   |             ...                                          |
   |  Result { status, exitCode, message?, patch? } (signed)  |
   |--------------------------------------------------------->|
   |                                                          |
   |  ... next Job, or socket close ...                       |
   |                                                          |
   |  on disconnect: reconnect with exponential backoff       |
   |  1s -> 2s -> 4s ... capped at 60s; reset on clean connect|
```

The job loop (`PortalConnection.RunAsync`): receive a message -> deserialize the envelope (a
malformed one is skipped) -> verify HMAC, replay-guard, and require `Kind == Job` -> deserialize
the `JobRequest` (malformed payload skipped) -> run it, streaming `Log` frames via a callback whose
`seq` increments atomically, with a per-job deadline -> send the terminal `Result`. On socket close
or an oversized frame the loop ends and `Program.Main` reconnects with capped exponential backoff
(`1s -> 2s -> 4s -> ... -> 60s`), resetting to 1s after a clean connection.

---

## Error and edge cases

- **Unauthenticated / replayed / non-Job inbound frames** are dropped **silently** on the wire (no
  oracle). A throttled local counter logs `forge-agent: dropped N unauthenticated/replayed
  frame(s)` only at powers of two (1, 2, 4, 8, ...) so an operator can see probing without log spam.
- **Malformed envelope or payload JSON** is skipped (the loop `continue`s)  -  it never crashes the
  agent.
- **Oversized inbound frame** (> 16 MiB running total) drops the connection (then reconnect).
- **Per-job timeout** (`FORGE_JOB_TIMEOUT_MIN`, default 180, range 1..1440) cancels the job and any
  child process tree; the agent stays up and returns exit `124`.
- **Hooks disabled:** `Build` with no `FORGE_BUILD_HOOK` succeeds with `"generated (no compile hook
  configured)"`; `Publish` with no `FORGE_PUBLISH_HOOK` returns `failed`.
- **Unsafe `jobId` or `baseId`** (traversal, separators, over-length) is rejected with
  `ArgumentException`, surfaced as a `failed` result.

---

## JSON serialization rules

All payloads use `ProtocolJson.Options` (`Messages.cs`):

- `JsonStringEnumConverter` with **no naming policy** -> enums serialise as their **member names**:
  `FrameKind` as `Hello`/`Job`/`Log`/`Result`, `JobVerb` as `Build`/`Update`/`Patchset`/
  `Publish`/`Status` (PascalCase on the wire).
- `DefaultIgnoreCondition = WhenWritingNull` -> null `message`/`patch`/optional `JobRequest` fields
  are omitted from the JSON.
- `WriteIndented = false` -> compact, single-line JSON.
- Property names are explicit camelCase via `[JsonPropertyName]` (`jobId`, `recipeJson`, etc.).

> The one place strings are lowercased rather than PascalCased is the `Hello.verbs` array, which is
> built from `Enum.GetNames<JobVerb>().Select(n => n.ToLowerInvariant())`. The verb you put **into**
> a `JobRequest.verb` is still the PascalCase enum string (e.g. `"Build"`).

`ProtocolJson.Deserialize<T>` throws `FormatException` on malformed input, which the receive loop
treats as a dropped frame.
