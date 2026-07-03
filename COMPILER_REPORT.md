# COMPILER_REPORT.md  -  CoinCreators build-pipeline guide

> Purpose: onboard/expand supported coins with **less guesswork**. Classify a coin, route it to the
> correct build pipeline, pre-empt dead-mirror (404) source rot, and know the per-coin gaps up front.
> Written 2026-06-14 from the full 22-base re-run. Companion docs: `D:\CoinCreators\FIX_LIST.md`
> (raw failure catalogue) and the memory files under `~/.claude/projects/D--/memory/`.

---

## 0. TL;DR  -  the mental model

A coin = **a base source tree + a recipe**. The recipe is deterministic (same recipe+base -> same source).
The hard part is **compiling that source into wallets for Linux + Windows (daemon + Qt GUI)**. Every base
falls into one of **7 build pipelines**, chosen by *detecting tree contents* (NOT by name). The single
biggest variable is the **toolchain era** the base's `depends/` pins (old Qt/boost can't compile on the
modern host; they need the gcc-10 container). Most "failures" are not real bugs  -  they're **dead download
mirrors** for old pinned tarballs; the fix is to fetch that tarball from a good mirror and stage it in the
shared `depends-sources` cache. Real per-source porting (the genuine code gaps) is a small, known list.

---

## 1. Infrastructure (current single-box loopback topology)

- **Box:** `38.128.232.157` (Hyperstack, Canada-1, env id 17593), user `ubuntu`, key
  `C:\Users\shir1\.ssh\hyperstack_canada`. 28 cores / 56 GB. gcc-13 / glibc-2.34 (Ubuntu 24.04).
- **Portal** (ASP.NET Core, `Foundry.Core`): `/home/ubuntu/foundry/app`, Kestrel `0.0.0.0:5443`,
  systemd unit `foundry`, env `/home/ubuntu/foundry/foundry.env`, DB `/home/ubuntu/foundry/data/foundry.db`.
- **Forge agent** (`forge-agent` systemd unit): dials the portal over `wss://127.0.0.1:5443/forge/agent`
  (loopback). 3 build slots (`FORGE_JOB_SLOTS=3`, capacity = 28 cores / `CoresPerSlot 8` = 3).
  Work dirs: `/home/ubuntu/forge/work/build-<id>-<guid>/` (the `<jobId>`).
- **The compile orchestrator:** `build-hook.sh`. Authoritative copy `D:\_work\build-hook.sh`; deployed to
  `/opt/forge-agent/build-hook.sh`. Invoked by the agent as `build-hook.sh <srcDir> <algo>`. It detects the
  tree type and runs the right pipeline. **Deploy atomically** (install to `.tmp` then `mv`).
- **depends source cache (SOURCES_PATH):** `/home/ubuntu/forge/depends-sources/`  -  every base's depends
  downloads land/are-read here once. **Stage rotted tarballs here** to skip dead mirrors. Local mirror of
  staged fixes: `D:\depends\`.
- **Build engine vs agent:** `BuildScheduler` assigns Queued coins to a server; the **Internal** in-app
  `BuildWorker` compiles via `WalletCompiler` (NO build-hook intelligence  -  do not use it for these coins);
  the **Remote** agent runs `build-hook.sh` (all the smarts). **All real builds must go Remote.**

### Delivery model (do not break this)
- **CORE (mandatory):** the agent's finished, pre-zipped packages are harvested into
  `App_Data/output/<coinId>/` and recorded as `BuildArtifacts` rows -> surfaced as **website download links**
  on `/Coins` and `/Coins/Details`. This is `BuildScheduler.HarvestRemoteArtifactsAsync` (runs on Remote
  success, before the GitHub plugin). Requires `BuildEngine__AgentWorkDir=/home/ubuntu/forge/work`.
- **ADDONS (optional, never block the core):** GitHub repo (`original-coinbase` + `changelog` branches),
  Discord. A plugin failure must never fail the build or suppress downloads.

---

## 2. The 7 build pipelines (dispatcher order in build-hook.sh)

The dispatcher checks these **in order**; first match wins. (See the `if/elif` block at the bottom of
`build-hook.sh`.)

| # | Detector | Function | Toolchain | Output |
|---|----------|----------|-----------|--------|
| 1 | `zcutil/build.sh` present | `build_zcutil` | project's own (zcutil) | **Linux daemon only** (Zcash forks) |
| 2 | `is_abc` (CMakeLists `project(bitcoin-abc` + `cmake/platforms/`) | `build_abc` | **host gcc-13**, Ninja | daemon+cli+tx, GUI best-effort |
| 3 | `needs_legacy_qt_depends` (configure.ac + `depends/packages/qt.mk` pins Qt **5.7-5.12**) | `build_legacy_depends_docker` | **focal gcc-10 docker** (`coin-build:focal`) | **full GUI** Linux + Windows (best-effort) |
| 4 | `needs_modern_qt_depends` (configure.ac + qt.mk pins Qt **5.13+/6**) | `build_host_autotools_depends` | **host gcc-13** | **full GUI** Linux + Windows |
| 5 | `is_real_cmake` (real `CMakeLists.txt`, not an IDE stub) | `build_cmake_linux/windows` | **host gcc-13** + depends | **full GUI** Linux + Windows |
| 6 | `needs_modern_autotools` (configure.ac C++20 / boost>=1.73, no special Qt) | `build_host_autotools_depends` | **host gcc-13** | daemon (GUI if qt present) |
| 7 | else (old simple autotools fork) | `build_autotools` | **focal gcc-10 docker** | Linux daemon (Windows best-effort) |

Notes:
- Pipelines 3/4 build the fork's **own** `depends/` (BDB 4.8 via `--with-incompatible-bdb`, boost, libevent,
  **Qt**) and `./configure --with-gui` -> collect `src/qt/<coin>-qt`. They have a **daemon-only fallback**
  (`--without-gui`) so the node never gets lost if Qt fails to link.
- Pipeline 2 (ABC) uses Ninja + `-DCMAKE_TOOLCHAIN_FILE=cmake/platforms/{Linux64,Win64}.cmake` and
  `-DBUILD_BITCOIN_{QT,WALLET}` flags, with `-DBUILD_BITCOIN_CHRONIK=OFF` (skip cross-rust). depends triple
  must match the platform file (`Linux64.cmake -> depends/x86_64-linux-gnu`).

---

## 3. Toolchain eras  -  THE key classifier

Old Qt/boost **cannot** compile on the modern host (gcc-13 / glibc-2.34): `boost` uses `PTHREAD_STACK_MIN`
as a compile-time constant (removed in glibc 2.34), and Qt <=5.12 `qbytearraymatcher.h` uses
`std::numeric_limits` without `<limits>` (rejected by gcc-11+). So:

| Era | Where | Compiler | Good for | Coins |
|-----|-------|----------|----------|-------|
| **Modern** | host (Ubuntu 24.04) | gcc-13 / glibc-2.34; mingw gcc-13 | Qt **5.15**, boost 1.73+, C++20 | Dash, Particl, DigiByte, Monacoin, Peercoin, Syscoin, Vertcoin, + all cmake bases |
| **Legacy** | `coin-build:focal` docker | gcc-10.5 / glibc-2.31; mingw gcc-9.3 | Qt **5.7-5.12**, boost 1.71, BDB 4.8 | BitcoinGold(5.9.6), Dogecoin/Pepecoin/Florincoin(5.7.1), Litecoin/Feathercoin(5.9.8), Myriadcoin(5.9.7), Pivx(5.9.7 via legacy variant), Ravencoin(5.12.11) |

**The classifier is the Qt version in `depends/packages/qt.mk`.** Qt 5.13+ -> host; Qt <=5.12 -> focal container.
(C++ std and boost version are secondary corroboration.)

The `coin-build:focal` image must carry the Qt-depends build prereqs: `bison flex gperf ninja-build python3
libtool libtool-bin automake autoconf pkg-config curl patch xz-utils` + the `imp` shim + `/opt/db4.8` +
`libb2-dev libgmp-dev libseccomp-dev`.

---

## 4. Classifying a NEW coin  -  decision tree

Run the probe (s.5) on the base tree, then:

```
zcutil/build.sh present?                         -> Pipeline 1 (zcutil)         [Linux daemon only]
CMakeLists has project(bitcoin-abc)?             -> Pipeline 2 (ABC)            [host, Ninja]
configure.ac AND depends/packages/qt.mk present?
    qt.mk version 5.7-5.12  (or 5.x <= 5.12)     -> Pipeline 3 (legacy/focal)   [full GUI]
    qt.mk version 5.13+ / 6.x                    -> Pipeline 4 (modern/host)    [full GUI]
real CMakeLists (not an IDE stub)?               -> Pipeline 5 (cmake/host)     [full GUI]
configure.ac with AX_CXX...20 / boost>=1.73?     -> Pipeline 6 (modern autotools)
else                                             -> Pipeline 7 (old autotools)  [Linux daemon]
```

Gotcha: many autotools forks ship a **stray `CMakeLists.txt`** (IDE helper)  -  pipelines 3/4 are checked
**before** `is_real_cmake` precisely so those don't get hijacked onto the cmake path (which would explode old
Qt/boost on the host). The `is_real_cmake` guard also rejects stubs containing "not meant to actually work".

---

## 5. The probe (gather these signals on a base tree)

`BASES=/home/ubuntu/forge/bases`. For a base `$B`:

```bash
# build system
[ -f $B/CMakeLists.txt ] && echo cmake; [ -f $B/configure.ac ] && echo autotools; [ -f $B/zcutil/build.sh ] && echo zcutil
git -C $B describe --tags                                   # version
grep -m1 _version $B/depends/packages/qt.mk                 # Qt era (THE classifier)
grep -hoE 'AX_CXX_COMPILE_STDCXX\(\[?[0-9]+' $B/configure.ac   # C++ std
grep -m1 _version $B/depends/packages/boost.mk              # boost era
ls $B/cmake/platforms 2>/dev/null                           # ABC?
ls $B/src/qt 2>/dev/null                                    # has a GUI at all?
grep -hoE 'with-gui|bitcoin_enable_qt' $B/configure.ac      # GUI configure support
```

Also note the **algorithm** and its extra libs: equihash -> `libb2`; verthash/gmp coins -> `libgmp`;
neoscrypt/x16r/etc are usually in-tree (no extra lib). These must exist in the image or the fork's depends.

Helper script already on the box: `/home/ubuntu/gui_probe.sh` (dumps Qt/GUI facts for a set of bases).

---

## 6. Per-base classification + status (the 22, as of 2026-06-14)

Status legend: GUI = full GUI both OSes . daemon = daemon both OSes . linux = Linux only . TBD = building/queued.

| Base | Family | Algo | Pipeline | Qt | Linux | Windows | Notes |
|------|--------|------|----------|----|-------|---------|-------|
| Bitcoin | PoW | sha256d | 5 cmake/host | 5.15 | GUI | GUI | reference |
| Groestlcoin | PoW | groestl | 5 cmake/host | 5.15 | GUI | GUI | |
| Namecoin | PoW | sha256d | 5 cmake/host | 5.15 | GUI | GUI | |
| Monacoin | PoW | lyra2rev2 | 4 modern/host | 5.15 | GUI | GUI | |
| DigiByte | PoW | scrypt | 4 modern/host | 5.15 | GUI | GUI | multi-algo/odocrypt |
| Vertcoin | PoW | verthash | 4 modern/host | 5.15 | GUI | GUI | verthash datafile |
| Peercoin | PoS | sha256d | 4 modern/host | 5.15 | GUI | GUI | |
| Dash | MN | x11 | 4 modern/host | 5.15 | GUI* | GUI* | dashbls subproject; confirming |
| Syscoin | MN | sha256d | 4 modern/host | 5.15 | TBD | TBD | NEVM; queued |
| Particl | PoS | sha256d | 4 modern/host | 5.15 | yes* | yes* | C++20; daemon proven, GUI TBD |
| Litecoin | PoW | scrypt | 3 legacy/focal | 5.9.8 | TBD | TBD | MWEB; GUI proven on test pair |
| Feathercoin | PoW | neoscrypt | 3 legacy/focal | 5.9.8 | GUI | GUI | |
| Dogecoin | PoW | scrypt | 3 legacy/focal | 5.7.1 | GUI | GUI | needed Qt5.7.1+zlib1.3+expat2.6.2 |
| Florincoin | PoW | scrypt | 3 legacy/focal | 5.7.1 | GUI | GUI | |
| Pepecoin | PoW | scrypt | 3 legacy/focal | 5.7.1 | TBD | TBD | needs zlib1.2.13+expat2.2.0 (older pins) |
| Myriadcoin | PoW | sha256d | 3 legacy/focal | 5.9.7 | TBD | TBD | multi-algo; building |
| BitcoinGold | PoW | equihash | 3 legacy/focal | 5.9.6 | TBD | TBD | libb2; building |
| Ravencoin | Token | x16r | 3 legacy/focal | 5.12.11 | TBD | TBD | needed Qt5.12.11; queued |
| eCash | PoW | sha256d | 2 ABC/host | 5.15 | daemon | daemon | **no Qt GUI** (ABC mingw Qt fails) |
| Verge | PoW | scrypt | 7 autotools/focal |  -  | linux daemon | NO | **Win = bundled Tor vs OpenSSL-4** (code gap) |
| Pivx | PoS | quark | 3 legacy/focal | 5.9.7 | GUI | NO | **Win daemon won't cross-compile (mingw `case DONE:`)** |
| Komodo | PoW | equihash | 1 zcutil |  -  | linux daemon | NO | **Linux-only by design** (Zcash/zcutil, no Qt) |

\* proven on the earlier test pair / earlier run; the live re-run finalizes these.

---

## 7. Mirror-rot  -  the #1 cause of "failures" (no code needed)

Old bases pin old source tarballs whose upstream URLs 404 (or whose fork's fallback mirror has an expired
cert, e.g. `depends.dogecoincore.org`). The depends build then dies fetching that file. **Fix = stage the
exact tarball in `depends-sources` from a good mirror.** The shared cache means one stage fixes every coin
needing that file+version.

**Signature in the log:** `Fetching <file> from <url>` then `curl: (22) 404` / `curl: (60) certificate has
expired` / `Error 60` / `Error 3`.

**Process (helper `/home/ubuntu/stage_one.sh <filename> <expected_sha> <url...>`):**
1. Read the expected sha from the coin's `depends/packages/<pkg>.mk` (`_sha256_hash`).
2. Fetch `<filename>` from a GOOD mirror; **compare sha256 case-insensitively** (`.mk` hashes are UPPERCASE,
   `sha256sum` is lowercase  -  lowercase both).
3. It stages into `depends-sources/` with the exact name. Then `scp` a copy to `D:\depends`.
4. Re-queue the coin (`Status=Queued`, clear `AssignedServerId/AssignmentKind/BuildStartedUtc/...`).

**Good mirrors:**
| Package | Good mirror |
|---------|-------------|
| Qt (qtbase/qttools/qttranslations) | `https://download.qt.io/archive/qt/<maj.min>/<ver>/submodules/<file>` (NOT `official_releases`, which drops old point releases) |
| zlib | `https://zlib.net/fossils/zlib-<ver>.tar.gz` |
| expat | `https://github.com/libexpat/libexpat/releases/download/R_<a>_<b>_<c>/expat-<ver>.tar.bz2` |
| openssl (old) | `https://www.openssl.org/source/old/<branch>/openssl-<ver>.tar.gz` |
| boost | `https://archives.boost.io/release/<ver>/source/boost_<u_ver>.tar.bz2` |
| general | the package's own `download_path`; then GitHub releases; then distro mirrors |

**Watch:** filename **suffix varies by Qt era**  -  `qtbase-opensource-src-5.7.1.tar.gz` vs
`qtbase-opensource-src-5.9.6.tar.xz` vs `qtbase-everywhere-src-5.12.11.tar.xz` vs
`qtbase-everywhere-opensource-src-5.15.x.tar.xz`. Always read `_suffix`/`_file_name` from the `.mk`.

**Already staged this run (mirrored to `D:\depends`):** Qt 5.7.1(.gz)/5.9.6/5.12.11 (+qttools+qttranslations
each), zlib-1.3, zlib-1.2.13, expat-2.6.2, expat-2.2.0. Plus the original ~102-file cache.

**Pro-tip for a new legacy coin:** it will walk a *chain* of rotted pins (Dogecoin went Qt -> zlib -> expat ->
...). Either grind it per-pass, or pre-stage by reading every `depends/packages/*.mk` file_name+sha and
fetching the ones not already cached.

---

## 8. The genuine code gaps (NOT fixable by staging  -  need porting)

| Base | Gap | Why | Disposition |
|------|-----|-----|-------------|
| Komodo | no Windows, no GUI | Zcash fork builds via `zcutil/build.sh`; upstream has no Qt/Windows in that path | **Linux daemon only  -  by design.** Accept. |
| Verge | no Windows | bundles **Tor**; mingw depends builds OpenSSL 4.0 whose removed APIs (`ENGINE_*`) break old Tor; Linux uses container OpenSSL 1.1 | Ship Linux; Windows needs OpenSSL-1.1-pin-for-mingw or `--disable-tor`. **Deferred.** |
| Pivx | no Windows | Linux GUI builds fine; the Windows daemon hits a real mingw compile error (`case DONE:` macro/enum) independent of Qt | Ship Linux GUI; Windows needs per-source porting. **Deferred.** |
| eCash | no GUI | Bitcoin-ABC Qt over mingw fails feature tests (`slog2`/`doubleconversion`/`atspi`); Linux GUI also didn't link | Ships daemon+cli both OSes. GUI = future ABC-specific work. |
| (general) | autotools-fork **Windows GUI** for very old Qt | old Qt over mingw is fragile (link/`numeric_limits`) | legacy pipeline 3 attempts it + daemon fallback; some land Win GUI (Dogecoin/Feathercoin/Florincoin did), some daemon-only |

---

## 9. Operational runbook (infra gotchas learned the hard way)

- **Force all builds Remote (no in-app race):** `BuildEngine__MaxConcurrent=0` in `foundry.env` -> the in-app
  `BuildWorker` runs **0 lanes** and claims nothing (else it races the scheduler and produces source-only
  "ghost" builds in ~8 s). The admin page `/Admin/RemoteServers` "Internal/in-app library" Enabled toggle is
  the *intended* control  -  a **staged code fix** makes `BuildWorker` honor it (`laneCount=0` when Internal
  disabled); until that's deployed, use `MaxConcurrent=0`.
- **Auto-settle test orders:** `Payments__AutoSettle=true` (PaymentMonitor settles awaiting orders with no
  on-chain deposit  -  test boxes only). Both env vars survive app swaps (env overrides appsettings).
- **DB settle (no restart):** to push queued coins without waiting on the monitor, set `Orders.Status='Paid',
  PaidUtc=now` and `CoinRequests.Status='Queued'` directly  -  the running scheduler dispatches them Remote.
- **Phantom slot:** orphaned builds leave `RemoteServers.InFlight` too high -> a slot idles with a backlog.
  Reconcile with `/home/ubuntu/reconcile.sh` (sets InFlight to the real running-hook count + re-queues
  phantom Building rows). Run whenever <3 slots are busy with coins Queued.
- **After any portal restart:** the agent must reconnect; if it wedges (`WebSocket Aborted`), `sudo systemctl
  restart forge-agent` (also clears orphaned build-hooks). Don't restart the portal mid-build unless needed.
- **Deploy the portal:** `dotnet publish src/Foundry.Core -c Release -r linux-x64 --self-contained -o
  D:\_work\app-publish` -> tar -> scp to box -> extract -> `systemctl stop foundry; mv app app.old; mv
  app.new app; systemctl start foundry`. Deploy `build-hook.sh` separately (atomic `install`+`mv` to
  `/opt/forge-agent/build-hook.sh`; no portal restart needed). The app build is from the LOCAL tree
  `D:\CoinCreators` (a git checkout of `MarkS0485/CoinCreators`; it has WIP  -  don't blind-commit).
- **External access (phone):** the Hyperstack firewall `cg-fw-canada-1` (id 1878, env canada-1) must allow
  ingress tcp/**5443**. The box itself is open (ufw inactive, iptables ACCEPT). API key `HYPERSTACK_API_KEY`
  in Windows env; base `https://infrahub-api.nexgencloud.com/v1/`; `POST core/firewalls/1878/firewall-rules`.
- **PowerShell + ssh:** PowerShell mangles inline ssh commands with quotes/pipes/`;`/`2>/dev/null`. **Always
  write a `.sh`, `scp` it, run it.** (The Bash tool is also available for POSIX.)
- **Recipe schemas:** web/DB form = `CoinRecipeForm` (camelCase, INT enums: `tier:0`, `coinType.family:0`);
  CLI = `coincreators-recipe/v1`. Genesis nBits use easy `0x1e0ffff0` (0x1d00ffff = effectively infinite).

---

## 10. Adding a brand-new coin (end-to-end checklist)

1. **Register the base** in `src/Foundry.Core/Models/Recipe/BaseCatalog.cs`: `new("<Name>", CoinFamily.X,
   "<version>", "<algo>", BaseStatus.Available, "<hook desc>", "<repo url>", "<commit-or-empty>")`. Tag-pinned
   bases check out by tag; tag-less by commit. Add a matching `BuildEngine:BaseTrees` entry if needed.
2. **Seed the base tree** on the box: `FORGE_BASES`/`seed-bases.sh` (shallow clone into
   `/home/ubuntu/forge/bases/<Name>`).
3. **Probe** the tree (s.5) -> **classify** (s.4) -> know which pipeline + toolchain era.
4. **Pre-stage** likely-rotted depends (s.7): walk `depends/packages/*.mk`, fetch any pinned tarball not in
   `depends-sources` from a good mirror (especially Qt for the coin's era).
5. **Queue a build** (the web flow via `D:\_work\queue_builds.py`  -  sets `Branding.*` so artifacts are named
   per coin; name coins `<Base>_<baseCamel>Base` for clarity) -> it routes Remote -> `build-hook.sh` runs the
   pipeline.
6. **Monitor** (`/home/ubuntu/loop_iter.sh` / `status_now.sh`); stage any 404s as they surface; reconcile
   slots if needed.
7. **Verify** the harvested download: `App_Data/output/<id>/*-linux-x64.tar.gz` (+ `-windows-x64.zip`) and
   `BuildArtifacts` rows; check the tarball contains the daemon (`*d`), `*-cli`, `*-tx`, and `*-qt` for GUI.
8. **Classify the result** into this report's s.6 table; if it's a real code gap, add it to s.8.

### Cheaper classification for the future
Build a one-shot **classifier script** that, given a base tree, prints `{pipeline, toolchain-era, qt-version,
algo-libs, predicted Win-GUI viability, depends tarballs not yet cached}`  -  that turns onboarding from
"queue and watch it fail" into "pre-stage then build once". The signals in s.5 are exactly its inputs.

---

## 11. Pending code work (not done  -  needs a deploy)

- **`BuildWorker` honor the admin Internal toggle** (staged in `D:\CoinCreators`, compiles): `laneCount=0`
  when the Internal `RemoteServer.Enabled=false`. Makes `/Admin/RemoteServers` the real source of truth so
  `MaxConcurrent=0` isn't required.
- **Downloads harvest** (`HarvestRemoteArtifactsAsync`)  -  deployed & validated (Peercoin), needs
  `AgentWorkDir` set (done in env). For **multi-box** agents, replace the local-fs harvest with an
  agent->portal artifact upload.
- **Windows GUI long-tail / code gaps** (s.8): Verge OpenSSL-1.1 mingw pin or `--disable-tor`; Pivx Windows
  mingw source port; eCash ABC mingw Qt; optionally a Komodo Windows path.
- **Scheduler**: treat "no permitted agent right now" as transient (already partly done); confirm no
  over-dispatch.

---

## 12. Key files & scripts (quick reference)

| Path | What |
|------|------|
| `D:\_work\build-hook.sh` | authoritative compile orchestrator (-> `/opt/forge-agent/build-hook.sh`) |
| `D:\CoinCreators\FIX_LIST.md` | raw per-failure catalogue |
| `D:\CoinCreators\src\Foundry.Core\Models\Recipe\BaseCatalog.cs` | the base roster |
| `D:\CoinCreators\src\Foundry.Core\Services\Build\BuildScheduler.cs` | assign + remote dispatch + harvest + GitHub |
| `D:\CoinCreators\src\Foundry.Core\Services\Build\BuildWorker.cs` | in-app lanes (keep at 0) + admin-toggle fix |
| `D:\_work\queue_builds.py` | submit one build request per base (base-reflecting names + branding) |
| `/home/ubuntu/stage_one.sh` | stage one rotted tarball (case-insensitive verify) |
| `/home/ubuntu/loop_iter.sh` . `status_now.sh` . `reconcile.sh` | monitor / verdict / slot reconcile |
| `D:\depends\` | local mirror of every staged rotted tarball |
| `~/.claude/projects/D--/memory/coincreators-*.md` | farm topology, build errors, delivery architecture, validation |
