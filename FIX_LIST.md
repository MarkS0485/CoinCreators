# FIX_LIST  -  Coin build-farm failures & fixes

Master catalogue of every distinct build failure seen on the Foundry/Forge farm, its root cause,
and the fix. Living doc: as the queue drains, new distinct failure signatures get appended to
s.7. Each entry: **Symptom** (the literal error), **Cause**, **Fix**, **Status**, **Files**.

Status legend:  FIXED & deployed .  fix known, not yet applied .  BESPOKE (per-base porting) .  OPEN.

Farm topology: portal **box1** (149.36.0.207, Norway) runs the web app + an **Internal** BuildWorker
(`Compile:Mode=local`). Remote build lanes are Forge agents over WSS: **a4000-norway** (149.36.0.88),
**a6000-1** (38.128.232.157), **a6000-2** (38.128.233.250)  -  both A6000s in Canada, deleted at 23:59 UTC.

---

## 1. Infrastructure / systematic (whole-farm) failures

### 1.1  Agents reject the portal TLS cert  -  "Unable to connect to the remote server"
- **Symptom:** agent logs `forge-agent: connection error  -  Unable to connect to the remote server`
  every ~1s, forever; `curl -k https://box1:5443/` from the *same box* succeeds (HTTP/2). tcpdump on
  the agent shows the TCP+TLS handshake **completes**, box1 sends its certificate (~1.9 KB), then the
  agent immediately sends FIN/RST. So it is a **TLS cert rejection presented as a connect failure**, not
  a network problem.
- **Cause:** `Forge.Agent/Trust/DevTrust.cs` pins box1's self-signed dev cert by SHA256 thumbprint  -
  taken from the cert **embedded in the agent binary at compile time**, or the `FORGE_DEV_CERT_SHA256`
  env override. box1's portal cert was regenerated (CN=149.36.0.207, notBefore 2026-06-13 00:30 UTC).
  Agents built from an **older** `a6000-agent.tgz` embed a stale thumbprint and reject the new cert.
  The a4000 happened to embed the matching cert, so only the A6000s failed.
- **Fix:** set the override to box1's live thumbprint, no recompile:
  `FORGE_DEV_CERT_SHA256=D2C3C947F5B95B13EF619685B7309A446905EB9D19DA484DA1EB31091CE57420` in
  `/home/ubuntu/forge/agent.env`, `systemctl restart forge-agent`. Get the live value with
  `echo | openssl s_client -connect 127.0.0.1:5443 | openssl x509 -noout -fingerprint -sha256`.
- **Status:**  both A6000s connect (zero errors). **Durability :** `deploy/forge/prov-a6000.sh` now
  computes box1's LIVE cert thumbprint (`openssl s_client ... x509 -fingerprint -sha256`) and writes
  `FORGE_DEV_CERT_SHA256` into agent.env at provision time, so a future cert rotation only needs a re-prov,
  never a recompile.
- **Files:** `src/Forge.Agent/Trust/DevTrust.cs`, agent.env on each box.

### 1.2  Agents fail EVERY job  -  "base tree for 'X' not found under .../forge/bases"
- **Symptom:** every coin dispatched to an agent fails instantly:
  `base tree for 'Bitcoin' not found under /home/ubuntu/forge/bases (expected base-Bitcoin or Bitcoin).`
  Hundreds of coins flip Queued->Failed in minutes (the queue "drains into Failed"). Triggered the
  moment 1.1 was fixed and the A6000s started pulling jobs with an empty `FORGE_BASES`.
- **Cause:** the agent's `BaseTreeResolver` (`src/Forge.Agent/BaseTreeResolver.cs`) **only resolves base
  trees already on disk**  -  by design it does NOT auto-clone ("cloning is the portal's responsibility").
  The portal (box1) auto-clones via `BaseTreeProvider.EnsureBaseTreeAsync` (`AutoClone=true`), so box1
  Internal builds work; freshly-provisioned agents have an empty `/home/ubuntu/forge/bases` and fail all.
- **Fix:** seed each agent's `FORGE_BASES` with all 22 base trees. New script
  `deploy/forge/seed-bases.sh` shallow-clones every base (manifest mirrors `BuildEngine:BaseTrees`) into
  `FORGE_BASES/<BaseName>`  -  exactly the name the resolver looks for (verbatim base name, e.g. `Bitcoin`,
  `Namecoin`, `eCash`). Idempotent; ~250 MB total; matches `BaseTreeProvider.CloneAsync` (tag -> shallow
  clone at tag; tag-less -> fetch pinned commit).
- **Status:**  all agents seeded (22 trees each). **Durability :** `prov-a6000.sh` runs `seed-bases.sh`
  before starting the agent AND the systemd unit has `ExecStartPre=/opt/forge-agent/seed-bases.sh` so a
  reboot/restart can never bring up a base-less agent. Proven on the 3rd box (mark-a6000-9, 13:06 UTC):
  22 trees seeded + gate-verified before the agent was enabled.
- **Files:** `deploy/forge/seed-bases.sh` (new), `src/Forge.Agent/BaseTreeResolver.cs`,
  `src/Foundry.Core/Services/Build/BaseTreeProvider.cs`.

### 1.3  A6000s connected but cannot compile autotools coins  -  no Docker image
- **Symptom:** agent builds that need the autotools image fail (`autotools needs docker` / no packages).
- **Cause:** `build-hook.sh` runs autotools bases inside `coin-build:focal` (BDB 4.8 + g++-10 toolchain).
  Freshly-provisioned A6000s had Docker but not the image.
- **Fix:** shipped box1's image (`0e1526a68ce3`, the serial-make BDB build) to both A6000s via
  `docker save coin-build:focal | gzip | ssh ... docker load`.
- **Status:**  all A6000s have `coin-build:focal`. **Durability :** `prov-a6000.sh` ships the image
  from box1 (`docker save | gzip | ssh ... docker load`) and **gates** on `docker image inspect` before
  starting the agent  -  aborts if the image is missing rather than starting a build-incapable agent.
  Also handles the new-box **firewall**: box1 fw 1877 needs an ingress tcp/5443 rule per agent public IP
  (the new mark-a6000-9 at 69.19.137.65 was silently dropped until added  -  `core/firewalls/1877/firewall-rules`).

### 1.4  box1 Internal compile failing  -  missing host build tools
- **Symptom:** box1 Internal builds error e.g. `CMAKE_C_COMPILER not set` on `native_protobuf`.
- **Cause:** box1 lacked `ninja-build/bison/flex/gperf` and the `imp` shim needed by the Qt depends.
- **Fix:** ran `server-setup.sh --no-image` on box1 + rebuilt the focal image there.
- **Status:**  box1 packages wallets again. **Files:** `deploy/server-setup.sh`.

### 1.5  Stale work-dir source  -  "Could not find a part of the path .../src/chainparams.cpp"
- **Symptom (historical, Jun 12):** pipeline logs `base tree X -> output Y` then
  `EXCEPTION: Could not find a part of the path '<work>/src/chainparams.cpp'` for many bases at once.
- **Cause:** the base->work copy / patch step hit a work dir whose `src/` wasn't fully populated (interrupted
  copy / corrupted cache from a prior crash).
- **Fix:** the build-hook now prunes sibling `build-*` dirs (preserving `_artifacts`) and clears zero-byte
  cache files before building; box1 redeploy (11:46) cleaned the `_work` tree. Not seen post-fix.
- **Status:**  resolved by cache-hygiene; **watch** s.7 in case any base re-surfaces it (would indicate a
  genuinely malformed base tree rather than a stale work dir).
- **Files:** `deploy/forge/build-hook.sh` (zero-byte guard, sibling prune).

### 1.6  DataProtection / secrets undecryptable after redeploy (Discord/Slack/GitHub)
- **Symptom:** Discord bot silent since midnight; settings secrets throw `CryptographicException`.
- **Cause:** DP keys lived inside the app dir and were lost on swap; secrets were encrypted under a dead
  dev key.
- **Fix:** `DataProtection:KeysDir=/home/ubuntu/foundry/data/dpkeys` (outside app dir); re-encrypted all 5
  secrets under the live key (purpose `Foundry.Core.Settings.AppSetting.v1`, app `Foundry.Core`).
- **Status:**  bot "Blacksmith" authenticates; 0 crypto exceptions.
- **Files:** `src/Foundry.Core/Program.cs`, cloud-init/env (`DataProtection__KeysDir`).

### 1.7  Slack ops channel rate-limited (noise, not a build failure)
- **Symptom:** portal log floods `Slack: chat.postMessage to C0B9B2G4HRD failed: ratelimited` many/sec
  when builds complete in bursts.
- **Cause:** one Slack message per build status change, no batching/backoff, against Slack's 1 msg/sec
  per-channel tier.
- **Fix (proposed):** coalesce/throttle Forge ops notifications (queue + drain at <=1/sec, or summarise
  per-minute). Cosmetic  -  does not affect builds.
- **Status:**  OPEN (low priority).

---

## 2. Toolchain-era problem (one image can't serve all 22 bases)

The bases span ~6 years of Bitcoin toolchain. `coin-build:focal` (Ubuntu 20.04; host g++-10 added,
**mingw gcc-9**, boost 1.71, OpenSSL 1.1, BDB 5.3 + BDB 4.8) is the middle ground; the edges break and
need per-era images (`coin-build:bionic` 18.04, `:focal` 20.04, `:jammy` 22.04) with the hook picking
per base. Today only focal exists.

| Base | Era issue | Needs |
|------|-----------|-------|
| Particl | Linux C++20 OK on g++-10; **Windows** `mingw gcc-9: unrecognized '-std=c++20' (did you mean c++2a)` | mingw gcc-10+ (Ubuntu 22.04 image) |
| Pivx | old boost 1.71 / Qt 5.9.7 depends fail on modern gcc | gcc-7 (Ubuntu 18.04/bionic image) |

---

## 3. Per-base autotools image deps ( added to focal Dockerfile)

`server-setup.sh -> build_autotools_image`. Rebuild to apply: `server-setup.sh --image-only --rebuild-image`.

| Symptom | Base | Fix (dep added) | Status |
|---------|------|-----------------|--------|
| `BLAKE2 crypto library not found` / `blake2b_init_param ... -lb2 ... no` | BitcoinGold | `libb2-dev` |  |
| `Package xorg-macros was not found in the pkg-config search path` | Dash | `xutils-dev` |  |
| `libgmp headers missing` | Syscoin | `libgmp-dev` |  |
| (Qt depends) `No module named 'imp'` in xcb_proto py-compile | many cmake | `imp` shim (`install_imp_shim`) |  |
| `aclocal: couldn't open directory 'm4'` | several forks | `mkdir -p m4` before autogen (build-hook) |  |
| autotools wants BDB 4.8 not image's 5.3 | most forks | `--with-incompatible-bdb` + /opt/db4.8 in image |  |

---

## 4. Bespoke build-system bases ( not generic Bitcoin autotools)

### 4.1  Komodo  -  `libdb_cxx headers missing` (persists regardless of image BDB)
- Komodo is a **Zcash/Komodo derivative**; it builds via `./zcutil/build.sh -j$(nproc)`, which runs its
  OWN depends (BDB 4.8, boost, libsodium, Rust/zcash crypto from source). Generic `./autogen && ./configure`
  cannot satisfy it (configure expects the depends-built BDB). **Real fix:** a per-base hook branch that
  runs `zcutil/build.sh`. Heavy (~30-60 min, needs rust). Daemon-only (no Qt GUI).
- **User note:** libdb_cxx needs the extra deps/build script with **read+write+execute** perms  -  may live in
  `src/`, `depends/`, or `build/`. The build-hook already does a `chmod +x` sweep of base scripts at the top
  (for nested `autogen.sh`/`ltmain.sh`); extend that to the zcutil/db build script for Komodo.

### 4.2  Pivx  -  old depends pins fail on modern gcc
- boost 1.71 (Linux) and Qt 5.9.7 (`numeric_limits` mingw) need an **Ubuntu 18.04/bionic gcc-7** container.
  **User note:** "PIVx was always a bastard  -  Ubuntu 18 + a docker container might be the key."

---

## 5. Autotools -> Windows (mingw) long tail ( per-fork source porting)

The Linux daemon builds reliably for the old forks; the **Windows** cross-build fails for reasons internal
to each fork's source/depends  -  these are per-fork porting tasks, NOT a single dep/image fix:
- `alloca.h: No such file or directory`  -  fork includes POSIX `alloca.h`; mingw lacks it -> source shim.
- `BLAKE2 crypto library not found` (mingw triplet)  -  needs libb2 for the *mingw* depends, not host.
- `libgmp headers missing` (mingw triplet)  -  host `libgmp-dev` does NOT satisfy the mingw build.
- `libdb_cxx headers missing` (mingw)  -  the mingw depends BDB isn't picked up by `config.site`.

cmake bases get the full Qt GUI on **both** platforms via depends and are the reliable path.

---

## 6. Known OPEN per-base issues ( need a look)

| Base | Symptom | Note |
|------|---------|------|
| eCash (cmake) | imp shim passes xcb_proto, then pinned old `libxkbcommon` fails `-Werror=array-bounds` under modern gcc | scope a `-Wno-error=array-bounds` to that depends pkg (build-hook `patch_depends_packages` already does this for libxkbcommon  -  verify it's taking) |
| BitcoinGold (equihash) | hook exits 7 (no packages, neither linux nor windows) | after libb2 added  -  re-check post image-rebuild |
| Dash (cmake) | `CMAKE_C_COMPILER not set` / "unable to find Unix Makefiles" | was box1 missing ninja/cmake (s.1.4)  -  re-check on a seeded agent |
| Peercoin | depends/exit-2 | per-base |

---

## 7. Harvested failures (live  -  appended each loop)

> Source: `BuildRuns` where `Outcome='Failed'`, harvested to `D:\_work\buildlogs\faillogs\`.
> Only **post-fix** (after 2026-06-13 12:40 UTC) failures with real compile logs are diagnostic; pre-fix
> rows are s.1.5 (stale work-dir) or reset-chaos stubs with no log.

### 2026-06-13 12:45 UTC  -  baseline harvest (16 historical rows)
- 14x s.1.5 `.../src/chainparams.cpp not found` (Jun 12, pre-cache-hygiene)  -  bases Komodo, eCash, Dash,
  Pivx, Pepecoin, Florincoin, Feathercoin, Dogecoin, DigiByte, Namecoin, Monacoin, Myriadcoin. Not
  reproduced post-fix; will confirm as queue drains.
- 2x `request has no stored recipe (RecipeJson is empty)`  -  coin1 `AutoSettleTest` (a non-coin test order,
  ignore).
### 2026-06-13 13:15 UTC  -  first post-fix harvest (Failed=47; real signatures live in `CoinRequests.LastBuildError`, not BuildRuns)
Remote-agent failures record on the CoinRequest, not as a `BuildRuns` row  -  so `harvest_fails.py` (which
reads `BuildRuns.Outcome='Failed'`) misses them. Real signatures came from `LastBuildError` + the agent
work dirs (`/home/ubuntu/forge/work/build-<id>-*/config.log`). Three distinct signatures:

**(a)  TRANSIENT  -  "no connected agent permitted for Build" (26x)**  -  spread across ALL bases (Pivx,
Bitcoin, Komodo, Particl, Dash, ..., not base-specific). Cause: the scheduler **fails** (rather than
requeues) a remote-targeted coin when, for that instant, no connected agent satisfies verb+base+free-slot
 -  which happened in bursts during the 12:30-13:06 UTC window while I was stopping/seeding/restarting agents
and provisioning the 3rd box. Not a real build failure. **Fix options:** (i) one-time reset Failed->Queued
for these (they build fine now agents are stable); (ii) *code* improvement  -  scheduler should treat
"no permitted agent right now" as a transient retry/hold, not a terminal Fail. **Status:**  (left Failed
per "don't requeue repeatedly"; safe to reset once if throughput matters).

**(b)  TRANSIENT  -  "transport error: agent connection closed" (8x)**  -  spread across bases
(Myriadcoin, Dash, Syscoin, Monacoin, Groestlcoin, Namecoin, Florincoin, Komodo). Cause: the agent's WSS
connection dropped mid-build  -  i.e. the `systemctl restart forge-agent` I issued during provisioning killed
in-flight jobs. Not a real build failure. Same disposition as (a).

**(c)  REAL  -  "build hook exited 7" (12x, = hook produced no wallet packages)**  -  bases: BitcoinGold(2),
Komodo(2), Vertcoin(2), Dash, Pivx, Groestlcoin, eCash, Particl, Verge. Splits into:
  - **Particl** (coin175, srv a6000-1)  -  agent `config.log`:
    `g++: error: unrecognized command line option '-std=c++20'; did you mean '-std=c++2a'?` ->
    `configure:6351: error: *** A compiler with support for C++20 language features is required.`
    **NEW finding:** the build used **gcc-9** (c++2a only), so even the **Linux** Particl build fails C++20
     -  contradicts the earlier s.2 assumption that Linux was fine on g++-10. The shipped `coin-build:focal`
    is defaulting to gcc-9 for this compile. **Fix:** ensure g++-10 is the *selected* compiler (image
    `update-alternatives` default and/or `CXX=g++-10` in the autotools hook), or move Particl to a 22.04
    image.  (image/hook change  -  deferred per "no more server work").
  - **Komodo (2)**  -  generic autotools path can't build a Zcash fork -> expected exit 7. See s.4.1 (zcutil).
  - **Pivx**  -  old depends on modern gcc -> s.4.2 (bionic image).
  - **eCash**  -  `libxkbcommon -Werror=array-bounds` -> s.6.
  - **BitcoinGold (2)**  -  equihash, no packages -> s.6 (re-check after libb2 image rebuild).
  - **Dash, Groestlcoin, Vertcoin, Verge**  -  these *do* build elsewhere (present among the 74 `Ready`
    BuildRuns); their exit-7 here coincides with the 12:56-13:11 restart window (e.g. Dash coin106
    `config.log` was clean/empty  -  interrupted, not a real compile error). Treat as transient (a/b).

**Net:** no NEW systematic build bug beyond the already-documented era/bespoke gaps (s.2, s.4, s.6). The 47
Failed = 34 transient (my provisioning churn) + ~5 known-bespoke + a few to re-confirm post image-rebuild.
The healthy lanes are producing `Ready` steadily (74->rising).

---

## 8. DEFINITIVE per-wallet root causes  -  full-log analysis (2026-06-13 ~14:30, all 243 logs)

Harvested every coin's full `CoinRequests.BuildLog` (streamed `[stdout]`/`[stderr]`) to
`D:\_work\buildlogs\alllogs\`, analysed by 4 parallel agents. Verbatim errors below; **fixes applied in
`deploy/forge/build-hook.sh` + the rebuilt `coin-build:focal` image**. Build paths: autotools->docker image;
cmake+depends->runs on the **host** (Ubuntu 24.04 / gcc-13); Komodo->zcutil.

| Base | Path | Verbatim error | Root cause | Fix | Status |
|------|------|----------------|-----------|-----|--------|
| **BitcoinGold** | autotools | `configure: error: The BLAKE2 crypto library not found` (`-lb2... no`) | image stale, missing `libb2-dev` | rebuild image (Dockerfile already has libb2-dev) |  image rebuilt |
| **Syscoin** | autotools | `configure: error: libgmp headers missing` | image stale, missing `libgmp-dev` | rebuild image (Dockerfile already has libgmp-dev) |  image rebuilt |
| **Vertcoin** | autotools | `configure: error: gmp bignum explicitly requested but libgmp is not available` | same libgmp gap (verthash needs gmp) | rebuild image |  image rebuilt |
| **Particl** | autotools | `configure: error: *** A compiler with support for C++20 language features is required` | image used g++-9 (stale; Dockerfile sets g++-10 default) | rebuild image **+** hook exports `CXX=g++-10 CC=gcc-10` in the docker build |  both |
| **Verge** | autotools | `fatal: not a git repository (or any parent up to mount point /)`  -  NEVER built (Ready+Failed both die) | `genbuild.sh`/`git describe` on a staged tree with no `.git` | hook `git init && commit` a throwaway repo before autogen |  hook |
| **Komodo** | (generic autotools  -  WRONG) | `configure: error: libdb_cxx headers missing` | Zcash fork; needs its own `zcutil/build.sh` (vendored BDB 4.8/rust), not generic configure | hook detects `zcutil/build.sh` -> runs it (daemon-only) |  hook (medium conf  -  rust/cclib may surface next) |
| **eCash** | cmake | Qt 5.15.5 `Feature 'xcb' was enabled, but the pre-condition ... failed` -> `depends ... qt ... Error 3` | Qt depends needs xcb stack the host lacks; cascades to "toolchain.cmake not found" | hook **wallet-only fallback** (retry `BUILD_GUI=OFF` / `NO_QT=1` -> ships the daemon) |  hook |
| **Pivx** | cmake | `qbytearraymatcher.h:103: 'numeric_limits' is not a member of 'std'` (Qt 5.9.7); boost 1.71 `Error 1` | old boost/Qt built under host **gcc-13** (cmake path runs on host); modern libstdc++ rejects them | hook wallet-only fallback (skips the old Qt); full GUI would need a bionic/g++-8 image (future) |  hook fallback (daemon only; GUI deferred) |
| **Groestlcoin / Dash / Bitcoin / Pepecoin** | cmake | `tar: .../depends-cache/...tar.gz: Cannot open` -> `Could NOT find Boost` / `No rule to make target .../build-248/.../libevent_core.a` | **cross-build contamination**: cmake bakes absolute `$SRC/depends` paths into cached configs; build-292 reused build-248's deleted prefix | hook drops shared `BASE_CACHE` (keeps relocatable `SOURCES_PATH`) -> each build self-contained |  hook |
| **Myriadcoin + 12 healthy bases** | mixed |  -  (no real error) | transient: agent drop / "no connected agent" / "transport error" mid-build (my provisioning churn) | none  -  retry; 0 source bugs across Bitcoin/Litecoin/Dogecoin/DigiByte/Namecoin/Monacoin/Dash/Feathercoin/Ravencoin/Pepecoin/Peercoin/Florincoin |  healthy |

**Key insight:** `Ready` (portal/local) vs `Failed` (remote agent) was never a clean pass/fail  -  the portal builds linux+win+mac and marks Ready if ANY target packages, while the agent build-hook treats one missing linux target as fatal `exit 7`. Many "Ready" coins never actually produced a usable wallet (e.g. all Verge, the Komodo "Ready" pair). The agent path with these fixes is now the more honest signal.

**Two image-level fixes (one action  -  rebuild the stale `coin-build:focal`):** libb2-dev, libgmp-dev, g++-10 default were all already in the Dockerfile; the deployed image predated them. Rebuilt + reshipped to all agents.

---

## 9. Build AUDIT  -  "Ready" coins are Linux-only (2026-06-13 ~16:00, 24 completed builds, 6 agents)

User flag: "builds are failing as complete  -  failures are in the build logs." Confirmed: **20/20 Ready coins
produced a Linux wallet ONLY; every Windows cross-build failed** ("windows autotools FAILED (non-fatal)" +
portal's any-package=Ready  false Ready). Three distinct Windows causes:

| Cause | Bases hit | Verbatim | Fix |
|-------|-----------|----------|-----|
| depends-sources not writable in container | most | `mkdir: cannot create directory '/home/ubuntu': Permission denied` / `cd: can't cd to .../forge/depends-sources` -> `make ... Error 1` |  build-hook now mounts `-v $SCACHE:$SCACHE` (deployed 15:40; unverified  -  0 builds finished since) |
| mingw kernel32 import lib | Feathercoin-138, Syscoin-129, Vertcoin-43 | `checking for GetModuleFileNameA in -lkernel32... no` -> `configure: error: libkernel32 missing` |  likely a knock-on of the depends failure (no mingw sysroot)  -  re-check after the mount fix |
| upstream mirror rot (old dep sources) | Pepecoin (openssl-1.0.2u), Vertcoin (gmp-6.2.1) | `curl (22) 404` / `curl (60) certificate has expired` / `curl (18) transfer closed` |  per-base old pins  -  pre-seed the source tarballs or add fallback mirrors |

**CRITICAL  -  artifact NAMING/COLLISION bug (all 200):** the build names binaries/packages from
`recipe.branding.binaryName`, NOT `identity.name`. The seed-200 script updated `identity` but not `branding`,
so every coin cloned from a base template inherited the template's name -> **filename collisions**
(coin77 & coin121 both emit `buildcoin00003-linux-x64.tar.gz`; Syscoin-129 & 63 both `buildcoin00018-*`;
all Vertcoin -> `buildcoin00007-*`).  Fixed in `seed-200.py` (now rewrites `branding.{binaryName,brandName,
confFileName,dataDirUnix,dataDirOther}`); requires a re-seed to take effect.

**build-hook `line 194: syntax error near 'do'`** (coins 5/24/27 lost even the Linux wallet): a
deploy-during-build race (`sudo cp` of the hook while the coin was mid-read). Current hook passes `bash -n`.
Mitigation: deploy hooks atomically (`cp` to temp + `mv`) so an in-progress read never sees a partial file.

**Net:** the cmake bases build Windows fine (full Qt depends); the **autotools forks reliably produce only the
Linux daemon**  -  their Windows cross-build is the long-standing best-effort gap (s.5), now quantified: 100% of
audited autotools Windows builds failed. The naming/collision bug is the most urgent (corrupts deliverables).
