# CoinCreators

**CoinCreators** is the unified solution for the coin-foundry service: a from-scratch
engine that generates buildable cryptocurrency source trees, and the public website /
customer portal that sells and drives it. The two halves started life as separate
repos (`Forge` and `Foundry.Core`) and are now developed together in one solution.

```
CoinCreators.slnx
 src/Forge.*            the engine   -  recipe -> buildable coin daemon source
 src/Foundry.Core       the web app  -  marketing site + customer portal + in-app build engine
 tests/                 Forge.* unit tests + Foundry.Core.Tests
```

## The two halves

### Forge  -  the engine

A from-scratch cryptocurrency **coin foundry**. Given a JSON recipe
(`coincreators-recipe/v1`), it generates a complete, buildable coin daemon source tree  -
forking a base chain, rewriting the chain identity (magic bytes, ports, address prefixes,
bech32 HRP, the genesis message), optionally patching economics/difficulty/checkpointing,
and either mining a fresh genesis block outright (Bitcoin/SHA-256d) or injecting a
self-mining loop so the daemon mines its own genesis on the build box (Dash/X11,
PIVX/Quark, Ravencoin/X16R). Fully standalone  -  no dependency on any external crypto
library. Ships the `forge` CLI (`src/Forge.Cli`) and an automation agent (`src/Forge.Agent`).

See [`docs/`](docs/)  -  start with [`USING-COINCREATORS.md`](docs/USING-COINCREATORS.md),
[`RECIPE-REFERENCE.md`](docs/RECIPE-REFERENCE.md) and [`ARCHITECTURE.md`](docs/ARCHITECTURE.md).
The build contract between the CLI and CI is pinned in [`CONTRACT.md`](CONTRACT.md).

### Foundry  -  the web app

The public sales/marketing website and customer portal (ASP.NET Core 10 MVC, ASP.NET
Core Identity, EF Core + SQLite). Customers describe a coin; the site generates the full
forkable source **in-process** by calling the Forge engine libraries directly, and
delivers it as a downloadable source zip. Includes accounts, a coin-spec submission form,
a "my coins / download when ready" dashboard, an in-app build engine (`BuildWorker`), and
an admin area. Payment and the demo self-terminate mechanism sit behind clean seams.

See [`docs/foundry/`](docs/foundry/)  -  [`SETUP.md`](docs/foundry/SETUP.md) and
[`OPERATIONS.md`](docs/foundry/OPERATIONS.md)  -  plus [`PRODUCTION.md`](PRODUCTION.md)
and [`deploy/`](deploy/).

## How they connect

Within this solution, `Foundry.Core` references the Forge engine projects directly via
`ProjectReference` (Forge.Core + the four generator projects: Pow, Masternode, Pos, Token).
Editing an engine library and the website in the same change is a single build  -  no
package round-trip. The `FORGE_LIB` compile constant stays defined so both recipe
validation and in-app generation are compiled in.

## Build & test

```powershell
dotnet build CoinCreators.slnx -c Release
dotnet test  CoinCreators.slnx -c Release --filter "Category!=Slow"
```

Run the website locally:

```powershell
dotnet run --project src/Foundry.Core
```

Migrations apply automatically on startup, so the SQLite DB is created on first run.

Run the engine CLI:

```powershell
dotnet run --project src/Forge.Cli -- new --recipe samples/mvp-moon.json --base <bitcoin-src> --out out/moon
```

CI (`.github/workflows/ci.yml`) builds and tests the solution, then offloads the heavy
proof to Linux/macOS runners: it generates a coin and compiles the real C++ daemon,
asserting the freshly built daemon accepts its own mined genesis.

## Security

Coordinated disclosure and the threat model are documented in [`SECURITY.md`](SECURITY.md).
