# Forge  -  security model

Forge generates coin source and, via `Forge.Agent`, runs builds on a host **driven by remote input**
from the portal. The agent is a privileged actor (it can compile and publish), so the channel is treated
as a high-value target. This documents the threat model, the implemented controls, and the operator's
responsibilities.

## Threat model
Assume an attacker who may: be a **malicious or compromised portal**, have **stolen the shared HMAC
secret**, or send **malformed/hostile frames, recipes, or patches**. The build box dials out (no inbound
port), but every received frame is attacker-influenceable.

## Controls (in code)
- **Closed verb set  -  no shell on the wire.** The channel accepts only `build/update/patchset/publish/
  status` (`JobVerb`); there is no "run arbitrary command" path. `ProcessRunner` uses `ArgumentList`
  with `UseShellExecute=false` (no shell interpolation); the algorithm argument is allow-list-validated
  by the generation pipeline; compile/publish run **only** operator-configured hook scripts
  (`FORGE_BUILD_HOOK`/`FORGE_PUBLISH_HOOK`)  -  never a path taken from the wire.
- **Authenticated, tamper-evident frames.** Every frame is an HMAC-SHA256 `SignedEnvelope` over a
  **length-prefixed** canonical encoding (kindtsnoncepayload  -  no separator ambiguity), compared in
  constant time (`CryptographicOperations.FixedTimeEquals`). TLS (`wss://`) is mandatory; the agent
  refuses any other scheme.
- **Replay protection.** A frame is accepted once, only if its timestamp is within +/-300 s and its nonce
  is unseen in that window. The nonce store is size-capped (degrades to rejection, never OOM); nonce
  length/charset and payload size are bounded before work.
- **Path containment.** Every filesystem target is canonicalised (`GetFullPath`) and required to stay
  under its root: patch `+++ b/...` paths (`PatchApplier`), the per-job output dir (`jobId`  -  slug-only +
  containment), and base resolution (`baseId`/`baseRef`  -  slug-only, no `..`, not rooted). A patch that
  names `../...` or an absolute path is **rejected, not written**.
- **Resource bounds / DoS.** Inbound frames are capped (16 MB); a per-job timeout (`FORGE_JOB_TIMEOUT_MIN`,
  default 180, max 1440) fails a runaway job and **kills its whole process tree** without bringing the
  agent down; the LCS diff has a cell cap and the patch applier bounds its offset search; hunk-header
  numbers parse overflow-safe (handled `FormatException`, never an uncaught `OverflowException`).
- **Secret handling.** The shared key is environment-only (`FORGE_AGENT_SECRET`), >= 256-bit, never on a
  command line, never logged. Rejected frames are dropped silently on the wire (no oracle) with a
  throttled local-only count for operator visibility.

## Operator responsibilities (deployment)
- **Least privilege.** Run `forge-agent` as a dedicated unprivileged user, ideally in a container/VM,
  with write access only to its base trees + work dir. A stolen secret's blast radius is the typed verbs
  plus the operator hooks  -  keep those hooks minimal and treat their arguments (`coinId`, `publishJson`)
  as untrusted input.
- **One secret per agent; rotate.** Provision secrets out-of-band (secret store / env), scope which
  coins/verbs each agent may serve at the portal, and rotate on suspicion.
- **Portal-side validation.** The portal must validate every `JobRequest` it signs (recipe schema, base
  allow-list)  -  defence in depth alongside the agent's own checks. See `docs/design/command-channel.md`.

## Known residual risks (accepted / future)
- **Single-job serving.** The agent processes one job at a time; a long build blocks new frames until it
  finishes or times out. This suits a dedicated build box; remote mid-build cancellation is bounded by
  the per-job timeout rather than an interactive abort.
- **No server-cert pinning.** TLS uses default CA validation; optional SPKI pinning of the portal endpoint
  is a possible future hardening (an attacker would still need the secret).
- **Host-path detail to the portal.** Log/result frames may include host paths; the portal is the trusted
  peer, but a *compromised* portal could harvest filesystem layout. Verbose detail can be kept local-only
  if that trust weakens.
- **Upstream trust.** A coin's buildability "depends only on upstream"; a compromised upstream **base
  tree** is outside this channel's boundary (it is the same trust you place in cloning that source).
