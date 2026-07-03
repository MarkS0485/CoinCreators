# Foundry (CoinGenerators)  -  Setup & Deployment Manual

> For the **deployer / operator** standing the platform up. The companion
> [`OPERATIONS.md`](OPERATIONS.md) covers running it day to day. The build-box
> provisioning artifacts are summarised in [`../deploy/README.md`](../deploy/README.md),
> and the public, in-app docs live at **`/docs`** (and **`/docs/api`** for the API
> explorer).
>
> **Ground rule:** every secret is supplied as an **environment variable referenced
> by name** in config  -  the secret value is never committed. Config keys, env-var
> names, routes and admin pages in this manual are all taken from the real code.

---

## 1. Overview & architecture

Foundry is the sales site + customer portal for a bespoke cryptocurrency foundry. It
is one **ASP.NET Core 10** web app (`src/Foundry.Core/Foundry.Core.csproj`, assembly
`Foundry.Core`, brand "CoinGenerators") that:

- sells and takes orders for coin builds (retail checkout in BTC/LTC, plus a white-label
  reseller token programme with an HMAC API);
- **generates coin source in-process** via the **Forge** foundry library (the engine at
  `D:\claude\CoinCreators` / repo `Forge`), mining a genesis block and producing a
  source zip  -  no external CLI is shelled for generation;
- **compiles** the generated source into per-platform wallet packages, either locally or
  by offloading to one or more **build boxes** (SSH and/or on-demand cloud);
- notifies operators (Slack / Discord ops channels, errors-only) and customers (a
  per-order private Discord channel, full lifecycle) and sends transactional HTML email.

### Moving parts

| Component | Where | Notes |
|---|---|---|
| Web app | Kestrel, `Foundry.Core` binary | MVC + Razor Pages + Identity; runs the background workers below |
| Forge engine | in-process library | recipe -> validate -> genesis -> source zip (see `Services/Build/BuildWorker.cs`) |
| Build boxes | local + remote SSH + cloud | compile wallets (cmake bases on host; autotools forks in a docker image; Windows via mingw `depends`) |
| Database | SQLite file | system of record (orders, users, payments). Keep it **outside** the app dir |
| Notifications | Slack + Discord | ops = errors-only; per-order customer Discord = full lifecycle |
| Email | ProtonMail SMTP via MailKit | `LogOnly` toggle; off = real sends |
| Payments | receive-only BTC/LTC pools | watches public Esplora explorers; holds no keys |

### Background workers (hosted services, all in `Services/`)

- **`StartupValidator`**  -  boot-time go-live config check (see s.7); warnings only, never blocks.
- **`BuildWorker`**  -  the build queue: claim -> generate -> compile -> deliver, with independent
  compile lanes (one per configured box) and a stuck-build reclaimer.
- **`PaymentMonitor`**  -  polls explorers for incoming payments.
- **Cloud build-farm services**  -  `FarmScaler`, `FleetReaper`, `BackfillScheduler`,
  `DayAheadPlanner`, `MaintenanceFallback`. All **inert by default** (gated on
  `Hyperstack:Enabled` + their own `Enabled`).
- **`CoinUpdateScheduler`**  -  scheduled "continuous update" rebuilds (off by default).
- **`SlackHeartbeat`**, channel initializers, seeders (admin/catalog/settings/remote servers).

---

## 2. Provision a server

Two supported paths. **Always use an on-demand instance, not spot, for the host**  -
the 22-coin census takes hours on one 4-core box and a spot reclaim wipes an in-flight
run (and any non-persistent DB). See [`../deploy/README.md`](../deploy/README.md).

### 2a. Cloud-init (one-shot)

Paste [`../deploy/cloud-init.yaml`](../deploy/cloud-init.yaml) as the VM's **user-data**
on a fresh Ubuntu 22.04/24.04 box. In order it:

1. installs `git`/`curl` + the **.NET 10 SDK** (via `dotnet-install.sh --channel 10.0`);
2. runs `deploy/server-setup.sh` -> host build toolchain + docker + the
   `coin-build:focal2` autotools image (so the box can also **compile** coins);
3. clones `Foundry.Core` (private repo  -  uses the injected `GH_TOKEN`);
4. `dotnet publish` self-contained linux-x64 into `/home/ubuntu/foundry/app`;
5. writes the `foundry.service` systemd unit + `/home/ubuntu/foundry/foundry.env`,
   creates the persistent data dir;
6. enables + starts the `foundry` service.

**Before it works**, replace every `__REPLACE__` placeholder in the `foundry.env`
`write_files` block (or inject them via your provider's secret mechanism). The DB is
deliberately placed at `/home/ubuntu/foundry/data/foundry.db`  -  **outside** the app
dir, so redeploys never wipe it. `Email__LogOnly=true` is the default  -  flip it once
the SMTP token is set.

Verify: `systemctl status foundry` and `/var/log/foundry-deploy.log`.

### 2b. Manual (single box)

```bash
# 1) provision the box as a build node (toolchain + docker + coin-build:focal2)
sudo bash deploy/server-setup.sh
# 2) install .NET 10 SDK (dotnet-install.sh --channel 10.0) on a build machine
# 3) build the shippable tarball (run on a build box, NOT where the app runs  -  DLL locks)
bash deploy/package.sh linux-x64        # -> artifacts/foundry-<ver>-linux-x64.tar.gz (+ .sha256)
# 4) scp the tarball to the server, extract into ~/foundry/app
# 5) install the systemd unit (see cloud-init.yaml for the exact unit) + foundry.env
# 6) sudo systemctl enable --now foundry
```

`deploy/package.sh` produces a **self-contained, ReadyToRun, stripped** build (no PDBs,
not trimmed  -  trimming breaks ASP.NET reflection; not single-file  -  the app needs its
content root on disk).

`server-setup.sh` is idempotent and distro-generic. Flags: `--no-image`, `--image-only`,
`--rebuild-image`, `--user NAME`. It waits out the first-boot `unattended-upgrades` apt
lock, installs host cmake/gcc/make + the **POSIX** mingw-w64 cross toolchain, docker, and
builds `coin-build:focal2` (Ubuntu 20.04 = boost-1.71 / OpenSSL-1.1 / BDB-5.3 / libfmt /
mingw-9.3-posix) from an embedded Dockerfile, also tagged `coin-build:focal` (the code's
default image name).

---

## 3. Configuration

Config layers (later wins): `appsettings.json` (committed defaults) ->
`appsettings.Production.json` (gitignored  -  **you create it** from
`appsettings.Production.json.example`) -> environment variables -> DB Settings overlay
(the `/Admin/Settings` page, for a handful of Email/GitHub keys). All paths in committed
config are **content-root-relative** and resolved at startup; override with absolute paths
on a real box (a fast, persistent volume).

### Sections that matter

| Section | Purpose | Go-live action |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | SQLite path | Point at a **persistent** dir, not the deploy folder. e.g. `Data Source=/home/ubuntu/foundry/data/foundry.db;Cache=Shared` |
| `Admin:Emails` | operator allowlist | Register the account **first**, then add its email here and restart -> granted the `Admin` role (idempotent). Placeholders/`*.example` are ignored. |
| `BuildEngine` | in-app generation | `AutoClone`, `WorkDir`, `MaxConcurrent`, `RetryStuckBuildsAfterMinutes` (30), `MaxAttempts` (3), and **`BaseTrees`**  -  22 build-proven bases, each `Path` (+`Repo`/`Tag`/`Commit` to auto-clone). Override `WorkDir`/`BaseTrees[*].Path` to absolute on a fast volume. |
| `Business` | invoice/receipt identity + Contact-form destination | Set real `Name`/`Email`/`Url`/`Tagline`. |
| `Email` | ProtonMail SMTP (MailKit) | `Host`/`Port`/`UseStartTls`/`FromAddress`/`Username`; `Password` is a Proton **SMTP token** (env/Production only); `LogOnly:false` to actually send. |
| `Compile` | wallet compilation | `Enabled` (default **false**), `Mode` `local`\|`ssh`, `Jobs`, `Targets` (`linux`/`windows`/`macos`), `AutotoolsDockerImage` (`coin-build:focal2`), `Ssh:{Host,User,Port,KeyPath,RemoteWorkDir,RemoteBuildCommand}`, and a `Boxes` **pool** (see s.9). |
| `Payments` | receive-only BTC/LTC | `PaymentWindowMinutes`, `MinConfirmations`, per-coin `AddressesFile` + `Explorers`. A coin with no valid addresses is **not offered at checkout**. |
| `Pricing` | live GBP rates | keyless `Sources` (CoinGecko/Coinbase/Blockchain.info); static fallbacks if a rate never fetched. |
| `WhiteLabel` | reseller token programme | `TokenTiers`, `DefaultDiscountPercent` (30), `MinTokens`/`MaxTokens` (10/120), `MaxBuildsPerWindow`/`BuildWindowHours` (3 per 12h), `Hmac:{SkewSeconds,NonceTtlSeconds}`. Reseller API secrets are **never config**  -  issued once in the admin UI, stored DataProtection-encrypted in the DB. |
| `GitHub` | post-build repo automation | `Enabled`, `Org`, `Private`, `TokenEnvVar` (`GH_TOKEN`), `Visibility` (collaborator perm). PAT scope must be classic **`repo` only**  -  the app validates at startup. |
| `Notifications:Mode` | ops emission policy | `ErrorsOnly` (default)  -  only errors + a small success allowlist reach **ops** Slack/Discord. `Firehose` sends all ops chatter. Does **not** affect the per-order customer Discord channel (always full lifecycle). |
| `Slack` | ops Slack | `Enabled`, `TokenEnvVar` (`SLACK_TOKEN`), `AutoCreateChannels`; channels `forge-errors`/`stack-errors`/`systems-monitor`/`server-messages`. (Lives in `appsettings.Development.json`; add the section to Production to enable.) |
| `Discord` | per-order + ops Discord | see s.5. |
| `Hyperstack` / `AutoScaling` / `Reaper` / `Backfill` / `Planner` / `Maintenance` | cloud build farm | All **inert by default**; gated on `Hyperstack:Enabled`. See s.9 + OPERATIONS s.3. |
| `Artifacts` | farm artifact serving | `Directory`, `SigningKeyEnvVar` (`FORGE_ARTIFACT_SIGNING_KEY`), `TtlMinutes`. Independent of `Hyperstack:Enabled` but useless without the key. |
| `ForgeAgents` | WSS command channel to remote agents | off by default; per-agent secret via `SecretEnvVar`. |
| `Serilog:LogDir` | rolling logs | point at a persistent, writable dir (`/var/log/foundry`). |
| `AllowedHosts` | host filter | real hostname(s), semicolon-separated. `*` only acceptable in Development. |

### `appsettings.Production.json`

Copy `src/Foundry.Core/appsettings.Production.json.example` ->
`appsettings.Production.json` (**gitignored**  -  holds the SMTP token) and fill in:
`AllowedHosts`, `ConnectionStrings`, `Admin:Emails`, `Email` (with `LogOnly:false`),
`Business`, `BuildEngine` (absolute persistent paths), `WhiteLabel`, `GitHub`, `Compile`,
`ForgeAgents`, `Serilog:LogDir`. Anything here overrides `appsettings.json` in Production;
or supply the same keys via env vars / user-secrets. **Never commit it.**

> **DataProtection key ring (important):** issued reseller API secrets and auth cookies
> are protected with the ASP.NET DataProtection key ring. With the default *ephemeral*
> ring, issued reseller secrets become unverifiable after a restart/scale-out and must be
> rotated. Persist the key ring on a backed-up, restricted directory (or a shared store)
> for production. (Called out in the Production example's `_WhiteLabelNote`.)

### Environment variables / secrets

Every secret is referenced by the **name** of an env var  -  set these on the box (in
`foundry.env` for systemd, or your provider's secret store). The value is read at call
time and never logged.

| Env var | Config key referencing it | What it's for | Where to get it | Breaks without it |
|---|---|---|---|---|
| `GH_TOKEN` | `GitHub:TokenEnvVar` | GitHub repo provisioning **and** the private-repo clone in cloud-init | GitHub -> Settings -> Developer settings -> **classic PAT, `repo` scope ONLY** (no `delete_repo`/`admin:*`/`workflow`) | Cloud-init can't clone the private repo; with `GitHub:Enabled=true`, post-build repo provisioning is skipped (StartupValidator warns) |
| `DISCORD_BOT_TOKEN` | `Discord:BotTokenEnvVar` | Bot calls: create roles/channels, set permissions, post, invite | Discord developer portal -> your app -> **Bot -> Reset Token** | No roles/channels created; per-order Discord does nothing |
| `DISCORD_CLIENT_SECRET` | `Discord:ClientSecretEnvVar` | OAuth2 "Connect Discord" code exchange | Discord portal -> **OAuth2 -> Client Secret** | The Connect-Discord callback fails |
| `SLACK_TOKEN` | `Slack:TokenEnvVar` | Ops Slack posts (`chat.postMessage`; channel auto-create) | Slack app -> **OAuth & Permissions -> Bot token** (`xoxb-...`); scopes `chat:write`, `channels:manage`+`channels:read`/`groups:write` | Ops errors not posted to Slack |
| `HYPERSTACK_API_KEY` | `Hyperstack:ApiKeyEnvVar` | NexGen/Hyperstack cloud build-farm API | NexGen Cloud / Hyperstack console -> API keys | Cloud provisioning unavailable (no-op while `Hyperstack:Enabled=false`) |
| `Email__Password` | `Email:Password` | ProtonMail SMTP token | Proton -> Settings -> **SMTP token** (not your login password) | With `LogOnly:false`, email sends fail; with `LogOnly:true` email is only logged |
| `FORGE_ARTIFACT_SIGNING_KEY` | `Artifacts:SigningKeyEnvVar` | HMAC-signs the short-lived URLs a booting cloud box uses to fetch the agent + base bundle (base64/raw, >=32 bytes) | generate a random >=32-byte key | Artifact minting **and** validation fail closed  -  cloud boxes can't fetch their payload |
| `FORGE_AGENT_<id>_SECRET` | `ForgeAgents:Agents[*].SecretEnvVar` | per-agent shared secret for the WSS command channel | generate >=32 bytes per agent, provision out-of-band | That agent can't authenticate on `/forge/agent` |
| (Kestrel cert) | `Kestrel:Certificates:Default` *(only if terminating TLS in-proc)* | direct HTTPS without a reverse proxy | your CA / Let's Encrypt | n/a if you front with nginx/caddy (recommended  -  see s.4) |

Notes: env-var double-underscore (`Email__Password`, `ConnectionStrings__DefaultConnection`)
is the .NET convention for nested keys. The GitHub PAT and Slack/Discord/Hyperstack secrets
are **never** written to config, logged, or shown in the UI.

---

## 4. Domain, TLS, reverse proxy

The brand is served at **root** (no path base): production is `coincreators.co.uk`.

- Bind Kestrel to plain HTTP (`ASPNETCORE_URLS=http://0.0.0.0:5000`) and put **nginx or
  caddy** in front to terminate `https://coincreators.co.uk` (and `www.`).
- Set `AllowedHosts=coincreators.co.uk;www.coincreators.co.uk` (semicolon-separated; never
  `*` in production).
- DNS: point A/AAAA records at the box  -  **manual external step.**
- The OAuth redirect, payment-window UX, and Discord invite all assume the root domain.
- Alternatively, point Kestrel at a cert directly (`Kestrel:Certificates:Default`), but a
  reverse proxy is the documented/recommended layout (cloud-init binds HTTP for exactly
  this reason).

---

## 5. Discord setup (full walkthrough)

The model: **one bot in one guild**; each **order** gets its own role (`order-{id}`) and a
**private channel** that grants that role plus the by-name `CoinCreatorsDev` staff role.
A customer gains access by being assigned the order role on connect  -  **membership IS the
access**. (See `Services/Discord/DiscordOrderProvisioner.cs`,
`Controllers/DiscordOAuthController.cs`.)

**All of the following are manual steps in the Discord developer portal.**

1. **Create the application + bot** at <https://discord.com/developers/applications>.
   - **Bot -> Reset Token** -> set as env var `DISCORD_BOT_TOKEN`.
   - **OAuth2 -> Client Secret** -> set as env var `DISCORD_CLIENT_SECRET`. The **Client ID**
     is public -> `Discord:ClientId`.
2. **OAuth2 -> Redirects:** add **exactly** `https://coincreators.co.uk/discord/callback`
   (the production default). It MUST match `Discord:RedirectUri` verbatim. Dev uses
   `https://localhost:7241/discord/callback`.
3. **Bot permissions:** the bot needs **MANAGE_ROLES + MANAGE_CHANNELS +
   CREATE_INSTANT_INVITE**. The OAuth scopes used by the connect flow are `identify` +
   `guilds.join`.
4. **Invite the bot** to your guild (server) with those permissions.
5. **Role hierarchy (critical):** in **Server Settings -> Roles**, drag the **bot's own role
   ABOVE** the order roles. Discord forbids a bot from assigning/managing a role at or above
   its own  -  if the bot role is too low, role assignment silently fails.
6. **Config:** set `Discord:GuildId` (your server id), optional `Discord:CategoryId` (a
   category  -  channel type 4  -  to nest per-order channels under), and
   `Discord:InviteChannelId` (a public channel the permanent server-invite link is minted
   from; falls back to the standing ops channel, else skips).
7. **`Discord:DevRoleName`** (default `CoinCreatorsDev`) is resolved-or-created
   automatically  -  staff in that role see **every** order channel; you never paste a role id.
   (`Discord:StaffRoleId` is an optional *additional* pre-existing role on every channel.)
8. **Ops channels:** set `Discord:OpsChannelsEnabled=true` to mirror the Slack ops channels
   (`forge-errors`/`stack-errors`/`systems-monitor`/`server-messages`) into standing Discord
   channels.
9. Turn it on with `Discord:Enabled=true`.

The `StartupValidator` (s.7) names the exact missing key/env var for each Discord gap.

---

## 6. Email / SMTP

The built-in `MailKitEmailService` sends transactional HTML mail (sign-up confirmation,
password reset, contact form, receipts/invoices) via **ProtonMail SMTP**.

1. In `appsettings.Production.json` (or env) set `Email:Host` (`smtp.protonmail.ch`),
   `Port` (587), `UseStartTls` (true), `FromAddress`, `FromName`, `Username`.
2. Generate a **Proton SMTP token** (Proton settings  -  **manual external step**, not your
   login password) -> set it as env var `Email__Password` / `Email:Password`.
3. Flip `Email:LogOnly` to **`false`** to actually send. While `true`, mail is only logged
   (StartupValidator warns).

A few Email keys (host/port/from/username/password/StartTLS) are also editable live at
**`/Admin/Settings`** (DB overlay)  -  and there's a **Send test email** button there.

---

## 7. First run

1. **DB auto-migrates on start.** EF Core migrations apply on boot (`Data/Migrations/*`);
   the catalogue, settings, admin allowlist and the internal RemoteServer row are seeded.
   No manual migration step. SQLite file is created if absent.
2. **Admin seeding:** register the operator account through the site, add its email to
   `Admin:Emails`, **restart**  -  it's granted the `Admin` role (idempotent).
3. **Verify with `StartupValidator` warnings** in the logs (`GO-LIVE:` lines) and the boot
   summary posted to the ops `server-messages` channel. It checks: admin allowlist, email
   sender (`LogOnly`/missing password), business identity, payment pools (a coin needs valid
   receive addresses or it's not offered), build base trees (Path-on-disk or AutoClone+Repo+
   Tag/Commit), Discord (each missing key/env var named) and Slack, plus a GitHub PAT
   least-privilege scope check. None of these block startup.
4. **Smoke test:** sign up -> confirm email -> submit a coin (a free **Demo** build is the
   easy path) -> watch it move Queued -> Building -> Ready in `/Admin/Builds` and download the
   artifact. Hit **`/health`** for the liveness + DB probe.

> Dev-only shortcut: `appsettings.Development.json` has `Testing:AutoCompleteOnSubmit` (free
> demo build, skips checkout) and `SeedDevData`. Both are **hard no-ops in Production**.

---

## 8. Deploy & upgrade

- **Package** with `deploy/package.sh` -> `artifacts/foundry-<ver>-linux-x64.tar.gz`
  (+ `.sha256`). Run it on a Linux build box or anywhere the app isn't running (a running
  app locks the DLLs).
- **systemd:** the unit (`foundry.service`) runs
  `/home/ubuntu/foundry/app/Foundry.Core` with `EnvironmentFile=.../foundry.env`,
  `Restart=on-failure`, and hardening (`NoNewPrivileges`, `ProtectSystem=full`,
  `PrivateTmp`). After `network-online` + `docker.service`.
- **Upgrade in place:** re-run `/home/ubuntu/foundry-deploy.sh` (written to the box by
  cloud-init). It is idempotent: clone-or-pull, re-run `server-setup.sh`, `dotnet publish`
  self-contained, **preserve `App_Data/_bases`** (the cloned base trees), stop the service,
  swap `app.new`->`app` (old kept as `app.old`), `daemon-reload`, restart.
- **Persistent DB** at `~/foundry/data/foundry.db` is outside the app dir and survives every
  redeploy. Back it up (OPERATIONS s.6).

---

## 9. Building coins at scale

Generation runs in-process; **compilation** is the bottleneck and is what you scale out.

- **cmake bases** (modern Bitcoin v28+/Namecoin nc29 era) build on the **host** toolchain.
- **autotools forks** (Litecoin/Monacoin/... needing boost-1.71/OpenSSL-1.1/BDB-5.3) build
  inside the **`coin-build:focal2`** docker image.
- **Windows** is cross-compiled via the Bitcoin `depends` system + mingw-w64 (POSIX threads)
   -  this is **slow** (depends builds many packages, incl. libfmt with cmake). macOS needs the
  box's own toolchain.
- Daemon/cli/tx binaries are **discovered by suffix**, excluding the `test_`/`bench_`/`fuzz_`
  **prefixes** (not the substring "test"  -  a coin literally named "TestCoin" once broke a
  substring match).

### The `Compile.Boxes` pool

Configure `Compile.Boxes[]` to run **one independent compile lane per box** (the
`BuildWorker` runs N lanes concurrently). Typical: box[0] = this host (`Mode=local`),
box[1] = a remote `ssh` box. Each box must be provisioned identically with
`server-setup.sh` so it runs the same recipes. Example:

```jsonc
"Compile": {
  "Enabled": true,
  "Boxes": [
    { "Name": "norway-internal", "Mode": "local", "Jobs": 8 },
    { "Name": "canada", "Mode": "ssh", "Jobs": 128,
      "Ssh": { "Host": "...", "User": "ubuntu", "KeyPath": "/var/lib/foundry/.ssh/box_ed25519",
               "RemoteWorkDir": "/home/ubuntu/cc-web" } }
  ]
}
```

When `Boxes` is empty, behaviour is the legacy single box derived from top-level
`Mode`/`Ssh`/`Jobs`.

### Adding more build boxes

- **Manual SSH box:** stand up a Linux box, run `sudo bash deploy/server-setup.sh` on it,
  add it to `Compile.Boxes` (or register it under **Admin -> Build boxes**), and ensure
  ssh/scp + the key reach it.
- **On-demand cloud (Hyperstack):** with `Hyperstack:Enabled=true` + `HYPERSTACK_API_KEY`
  set, use **Admin -> Build boxes -> Provision cloud** to order a box per tier (PAID class so
  it can serve customer builds  -  spot candidates are skipped for paid). The box boots from
  cloud-init, fetches its self-contained agent + base bundle from the signed `Artifacts`
  endpoint, and dials in. Per-GPU pricing (A4000 Norway / A6000 Canada) and a never-fails
  CPU-only fallback tail are configured under `Hyperstack:Tiers` with hard budget caps
  (`Paid <= $2/hr`, `Testing <= $0.50/hr`). The independent **Reaper** is the cost-leak
  backstop (see OPERATIONS s.3). **Spot reclaim warning:** a reclaimed box loses its in-flight
  run; recover by relaunching via cloud-init.
