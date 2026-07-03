# Foundry (CoinGenerators)  -  Operations Manual

> For whoever **runs the platform day to day**. Standing it up is covered in
> [`SETUP.md`](SETUP.md); build-box provisioning artifacts are in
> [`../deploy/README.md`](../deploy/README.md); the customer-facing docs are on the live
> site at **`/docs`**, and the interactive API explorer at **`/docs/api`**.

---

## 1. Admin area tour

The console lives under **`/Admin`** (any account whose email is in `Admin:Emails` gets the
`Admin` role on startup). The left sidebar (`Areas/Admin/Views/Shared/_AdminLayout.cshtml`)
has these sections  -  each is a controller in `Areas/Admin/Controllers/`:

| Nav item | Route | What an operator does here |
|---|---|---|
| **Dashboard** | `/Admin` | KPIs, finance charts, and read-only status cards (incl. the GitHub PAT scope verdict). |
| **Orders** | `/Admin/Orders` | The source-of-truth order list (filter by status/tier, search, paginate). Detail page: per-attempt build history, printable **Invoice**/**Receipt**, **Download** artifact, and lifecycle actions **Requeue / Mark Ready / Mark Failed / Cancel**. |
| **Tickets** | `/Admin/Tickets` | Support tickets  -  staff-opened tickets + multi-line replies. |
| **Payments** | `/Admin/Payments` | Payment records (filter by status), detail, **Approve** (manual settlement), **Export CSV**. |
| **Wallets** | `/Admin/Wallets` | The receive-address pools (BTC/LTC) and their watch state. |
| **Builds** | `/Admin/Builds` | The build queue/status, per-build log + per-attempt history (also exposed at `/api/v1/builds/{id}/log`). |
| **Catalog** | `/Admin/Catalog/Products` | The product catalogue / coin variants and pricing. |
| **Resellers** | `/Admin/Resellers` | White-label accounts: flag a reseller, issue/rotate the API key (the secret is shown **once**, stored encrypted), token balance/ledger. |
| **Users** | `/Admin/Users` | Moderation: password reset, ban/unban, confirm email, per-user detail. |
| **GitHub** | `/Admin/Github` | GitHub provisioning status + the PAT scope check; re-validate the token. |
| **Analytics** | `/Admin/Analytics` | Visitor/user analytics + session replay. |
| **Build boxes** | `/Admin/RemoteServers` | The build-box registry (add/edit/enable/delete SSH boxes) **plus the cloud UI: Provision cloud / Cancel cloud** (Hyperstack). See s.3. |
| **Broadcast** | `/Admin/Broadcast` | Client-side tx broadcast tool  -  the signing key never leaves the browser; the server only **relays** a signed raw tx. Also records refund tx ids. |
| **Notifications** | `/Admin/Notifications` | View notification policy; **Test Slack** (per channel kind) and **Test Discord** (per channel id). |
| **Settings** | `/Admin/Settings` | DB-backed live overrides for **Email** (host/port/from/username/password/StartTLS) + **GitHub** (Enabled/Org/Visibility/PAT override). Changes apply immediately, no restart. Secret fields: blank = leave unchanged, **Clear** = unset. **Send test email** + **Revalidate GitHub token** buttons. |

> Settings caveat: only the catalogued Email/GitHub keys are writable here  -  everything else
> is config/env. Unknown/spoofed keys are ignored.

---

## 2. The build lifecycle

Driven by `Services/Build/BuildWorker.cs`. Statuses are `CoinRequestStatus`:
**Queued -> Building -> Ready** (or **Failed** / **Expired**).

1. **Order -> payment.** A retail order checks out in BTC/LTC; `PaymentMonitor` watches the
   coin's receive addresses on public explorers and settles the order. (Reseller/API builds
   are funded by a token instead  -  and **jump the queue** ahead of retail.)
2. **Claim.** Each compile **lane** atomically claims the oldest Queued request it owns
   (unassigned, or assigned to the Internal box), flips it to **Building**, stamps
   `BuildStartedUtc`, bumps `BuildAttempts`. A `ClaimGate` serialises claims across lanes.
3. **Generate (genesis).** Under the `GenerationGate` (serialised across lanes  -  shared Forge
   runner + base-tree clone): assemble recipe from stored form -> validate -> ensure base tree
   (auto-clone if authorised) -> **Forge generates source + mines genesis** -> zip the tree as
   `{binary}-src.zip`. The coin stays **Building** (never prematurely Ready).
4. **Compile (linux + windows).** The gate is released so other lanes can generate while this
   lane runs the long compile. Post-build steps run on the generated tree: **GitHub repo
   provisioning** (if enabled) and **wallet compilation** (`CompileStep` -> `WalletCompiler`).
   Each post-build step is resilient  -  a failure is logged + sent to ops Slack `forge-errors`
   but never undoes the build.
5. **Deliver.** Only after all stages does the request become **Ready** (`BuildFinishedUtc`
   set); the customer's Discord channel gets the "downloads are ready" message.

**Where artifacts land:** the source zip + wallet packages are written under
`App_Data/output/{requestId}/` and recorded as `BuildArtifact` rows. Wallet packages are
named `{binary}-{platform}-x64.tar.gz` (linux/macos) / `.zip` (windows). Demo artifacts
expire after 90 days. The unzipped work tree under `BuildEngine:WorkDir` is deleted after a
successful build.

**Retries / stuck-reclaim:** a build stuck in Building past
`BuildEngine:RetryStuckBuildsAfterMinutes` (30) is reclaimed to **Queued**; once
`BuildEngine:MaxAttempts` (3) is exceeded it is **parked Failed**. A Failed build
**idempotently refunds** the reseller token (a `Refund` ledger entry, +1 balance) and sets
`RetryAllowedFree` so the customer can re-queue without a new charge; retail orders are never
re-charged. A daily sweep logs/Slacks queue health (queued/building/ready/failed).

---

## 3. Build boxes

Three kinds, all in **Admin -> Build boxes** (`/Admin/RemoteServers`):

- **Internal box**  -  the in-app Forge library (1 concurrent build). Always present (seeded).
- **Remote SSH boxes**  -  add a row (host/user/key/cores/ram) or configure `Compile.Boxes`.
  Capacity is `min(cores, ram/2)` build threads. Provision the box first with
  `deploy/server-setup.sh` (SETUP s.9).
- **On-demand cloud (Hyperstack)**  -  **Provision cloud** orders a box for a chosen tier
  (`small`/`medium`/`large`/`cpu`) as a **Paid-class** box so it can serve customer builds
  (spot candidates are skipped for paid). The picker shows each tier's primary flavour,
  region, GPU, live availability and `$/hr` (best-effort  -  provider hiccups never break it).
  **Cancel cloud** terminates the VM and closes the cost line + offlines the row.

The automated cloud farm (all **inert** unless `Hyperstack:Enabled=true` **and** each
service's own `Enabled=true`):

- **`FarmScaler`** (`AutoScaling`)  -  climbs the `TierOrder` ladder for Paid demand, never
  tearing a box down before `MinLifetimeMinutes` (boxes bill by the hour), capped at
  `MaxBoxes`.
- **`FleetReaper`** (`Reaper`, `Enabled` defaults **true** so it's live the moment Hyperstack
  is on)  -  the provider-driven cost-leak backstop: reaps orphan boxes (no enabled DB row,
  past `OrphanGraceMinutes`), runaways past `MaxLifetimeMinutes`, and reconciles vanished
  rows. `HourlySpendCeiling` raises an **alarm** but never kills healthy in-budget paid boxes.
  Orphan-reaping is auto-suppressed in Development.
- **`BackfillScheduler`** / **`DayAheadPlanner`** / **`MaintenanceFallback`**  -  opportunistic
  maintenance on already-paid idle time; all off by default, paid demand always preempts.

> **Spot-reclaim warning.** Spot boxes (the `cpu`/Testing tier, `$0.40` A6000) are reclaimed
> **without notice**. A reclaimed box **loses its in-flight run and any local (non-persistent)
> DB**. Backfill work is requeued/resumable; a customer build on the box must be re-queued.
> Recover a host by relaunching a VM from `deploy/cloud-init.yaml`. **Never** put the
> system-of-record DB on a spot box  -  keep it on the persistent host at `~/foundry/data`.

---

## 4. Notifications & Discord

Two distinct surfaces, governed by `Notifications:Mode`:

- **Ops channels (errors-only).** `Mode=ErrorsOnly` (default) lets only errors + a small
  success allowlist reach the **Slack** ops channels (`forge-errors`, `stack-errors`,
  `systems-monitor`, `server-messages`) and the standing **Discord** ops channels (when
  `Discord:OpsChannelsEnabled=true`). This keeps the channels a clean error list for an
  automated auto-fix Slack poller to harvest. `Mode=Firehose` adds all ops chatter.
- **Per-order customer Discord (full lifecycle).** **Always** receives the complete order
  lifecycle regardless of `Notifications:Mode`  -  build started/progress/genesis-mined/
  succeeded/failed (customer-facing messages are sanitised; raw errors go to ops only).

**How a customer links Discord and what they see** (`Controllers/DiscordOAuthController.cs`):

1. From their account (Manage -> Discord) they click **Connect** -> OAuth2 (`identify` +
   `guilds.join`), guarded by a data-protected, user-bound, 10-minute state cookie (CSRF).
2. On callback the app force-joins them to the guild, persists the `DiscordUserLink`, and
   **reconciles all their orders**  -  for each, resolve-or-create the `order-{id}` role + the
   private channel (granting the order role + `CoinCreatorsDev`), and assign them the role so
   the channel becomes visible (**membership IS the access**). New-channel creation is capped
   at 25 per reconcile.
3. They then see a private channel **per order** carrying every update for that coin.
   **Disconnect** removes their role assignments (losing channel access) but leaves the
   per-order roles/channels intact.

Test from **Admin -> Notifications**: **Test Slack** (pick a channel kind) and **Test Discord**
(supply a channel id).

---

## 5. Email

Transactional HTML mail via `Services/Email/MailKitEmailService.cs` (ProtonMail SMTP):
sign-up confirmation, password reset, contact form, and **receipts/invoices**. The
**`Email:LogOnly`** toggle is the master switch  -  `true` logs the message instead of sending
(safe default until the SMTP token is in place), `false` sends for real. Edit Email settings
live at **/Admin/Settings** and use **Send test email** to confirm. The StartupValidator warns
on `LogOnly=true` or a missing password.

---

## 6. Backups

**The SQLite database is the system of record**  -  orders, users, payments, resellers,
tickets, build history, Discord links. On a standard deploy it is at
**`~/foundry/data/foundry.db`** (cloud-init) or wherever
`ConnectionStrings:DefaultConnection` points (the Production example uses
`/var/lib/foundry/foundry.db`).

- **Back this file up** on a schedule (the DB plus the `-wal`/`-shm` sidecars if present; for
  a consistent snapshot prefer `sqlite3 foundry.db ".backup ..."` or a stop-then-copy).
- **Artifacts are reproducible**  -  the generated source/wallet zips under `App_Data/output`
  and the base trees under `App_Data/_bases` can be regenerated; they do not need the same
  backup rigour as the DB (though re-cloning base trees costs time/bandwidth).
- **Also back up** `appsettings.Production.json` (secrets) and  -  for issued reseller API
  secrets and auth cookies to survive  -  the **persisted DataProtection key ring** (see SETUP
  s.3). With an ephemeral key ring, restoring the DB alone leaves issued reseller secrets
  unverifiable.

---

## 7. Monitoring & logs

- **Serilog** writes console + daily rolling files under `Serilog:LogDir` (`logs/` relative,
  or `/var/log/foundry` in Production). The startup `GO-LIVE:` lines and the per-build logs
  are here.
- **Health probe:** `GET /health` (liveness + DB check)  -  wire it to your uptime monitor.
- **Build queue:** the daily sweep logs + Slacks a queue-health line
  (queued/building/ready/failed); `/Admin/Builds` shows live state.
- **systemd:** `systemctl status foundry`, `journalctl -u foundry`. Cloud-init deploys log to
  `/var/log/foundry-deploy.log`.
- **Ops Slack/Discord** (errors-only) is the first place failures surface.

---

## 8. Troubleshooting

| Symptom | Likely cause / fix |
|---|---|
| **Customers can't link Discord** ("connect isn't available") | A required Discord setting is missing. The `Connect` action logs the exact reason (`Discord:Enabled` false / `ClientId` empty / client-secret env var unset). Cross-check the **StartupValidator** `GO-LIVE:` lines  -  each names the precise key/env var. |
| **Discord links but no channels appear** | Bot can't create/assign. Confirm `DISCORD_BOT_TOKEN` is set, `Discord:GuildId` is correct, the bot has **MANAGE_ROLES + MANAGE_CHANNELS**, and crucially the **bot's role is ABOVE the order roles** in the server's role list. |
| **OAuth callback fails the security check / token exchange** | `Discord:RedirectUri` must **exactly** match a registered OAuth2 redirect (`https://coincreators.co.uk/discord/callback`); behind a proxy set it explicitly. State cookie is 10-min  -  a slow round-trip just needs a retry. |
| **Build fails "no daemon binary produced"** | The daemon/cli/tx are discovered by suffix excluding the `test_`/`bench_`/`fuzz_` **prefixes**. If a real build produced nothing, check the build log for a compile error. For **autotools** forks the `coin-build:focal2` image must exist and carry cmake + libfmt (needed by the modern forks' configure and the `depends` cross-build)  -  rebuild with `server-setup.sh --rebuild-image`. |
| **Windows build hangs / disk filling** | The Windows cross-build runs the Bitcoin `depends` system (slow, large) under `depends/<triplet>`. It needs disk headroom; clear stale `WorkDir`/`depends` caches and ensure the **POSIX** mingw alternative is selected (server-setup.sh does this). |
| **Wallet compile silently skipped** | By design `Compile` degrades gracefully: disabled, missing toolchain, unreachable ssh box, or a failed target each log a clear line and are skipped  -  they **never fail the build**. Check the build log for the `Compile(...)` line. |
| **Spot box reclaimed mid-build** | Re-queue the affected order (`Admin -> Orders -> Requeue`); backfill work is auto-requeued. Relaunch a replacement via cloud-init. Never run customer builds on the spot/`cpu` tier for paid work  -  the allocator already skips spot for Paid. |
| **Cloud provision says "no capacity"** | The tier's whole candidate chain is out of stock or over its budget cap. Try another tier; the chains end in always-in-stock CPU-only flavours, so persistent failure usually means a budget cap (`Paid <= $2`, `Testing <= $0.50`) or a missing/invalid `HYPERSTACK_API_KEY`. |
| **Payment not settling** | `PaymentMonitor` polls the configured `Explorers`; check connectivity and that the order's address is in the pool. Manually settle via **Admin -> Payments -> Approve** if the chain confirms but the watcher missed it. |
| **No coin offered at checkout** | That coin's `payment-pools/*.json` has no valid receive addresses (validated against the bech32 HRP). Populate it and restart. |

---

## 9. The API (white-label resellers)

The programmatic surface is **`/api/v1`** (`Controllers/Api/*`), authenticated with an
**HMAC-SHA256** scheme (no cookies). Endpoints include:

- `POST /api/v1/builds`, `GET /api/v1/builds`, `GET /api/v1/builds/{id}`,
  `GET /api/v1/builds/{id}/log`, `GET /api/v1/builds/{id}/download`
- `GET /api/v1/variants`, `GET /api/v1/pricing`
- `GET /api/v1/credits`, `POST /api/v1/credits/orders` (token purchase)
- `GET /api/v1/account`, `POST /api/v1/account/rotate-key`

**HMAC scheme** (`Services/Api/Hmac/*`). The client signs a canonical request string:

```
METHOD|path|canonicalQuery|SHA256hex(body)|unixSeconds|nonce|keyId
```

(method upper-cased; query keys sorted ordinal, values decoded then re-encoded; empty body
hashes empty bytes) with the reseller's secret key, then sends these headers:

| Header | Value |
|---|---|
| `X-CC-Key` | the public API key id |
| `X-CC-Timestamp` | unix seconds (skew-checked, `WhiteLabel:Hmac:SkewSeconds` = 90) |
| `X-CC-Nonce` | per-request nonce (replay-guarded, `NonceTtlSeconds` = 180) |
| `X-CC-Signature` | base64 HMAC-SHA256 of the canonical string |

Errors are RFC7807 `application/problem+json` with a stable `code` extension. The builds
endpoint is rate-limited to `WhiteLabel:MaxBuildsPerWindow` per `BuildWindowHours` (3 per
12h -> `429`). The reseller's secret is issued **once** in **Admin -> Resellers** (or rotated
via `POST /account/rotate-key`) and stored DataProtection-encrypted  -  it is never recoverable
later.

**Discovery:** the interactive Swagger/OpenAPI explorer is at **`/docs/api`** (OpenAPI JSON
at `/docs/api/v1/swagger.json`); the written API guide with a signing walk-through is at
**`/docs/api-guide`** (linked from the public docs hub `/docs`).
