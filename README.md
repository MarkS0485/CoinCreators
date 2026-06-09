# CoinCreatorsWebsite

Public sales/marketing website and customer portal for the **CoinCreators** coin-foundry
service (JACK org). Customers describe a coin; the site generates the full forkable coin
source **in-process** using the CoinCreators foundry library, and delivers it as a downloadable
source zip.

This repo is the **core web app**: marketing pages, accounts, a coin-spec submission form,
a "my coins / download when ready" dashboard, and an in-app build engine — all over a
self-contained SQLite database. Payment and the demo self-terminate mechanism are behind clean
seams.

## Stack

- **ASP.NET Core 10 MVC** with ASP.NET Core Identity (individual user accounts).
- **EF Core + SQLite** — a single self-contained file DB (`coincreators.db`), no external
  server. One `AppDbContext : IdentityDbContext` holds both Identity and app tables.

## Project layout

```
CoinCreatorsWebsite.sln
src/CoinCreatorsWebsite/
  Program.cs                      Identity, EF Core SQLite, DI, hosted services
  appsettings.json                connection string + BuildIntake/BuildOutput + BuildEngine
  Data/AppDbContext.cs            single context (Identity + app tables)
  Data/Migrations/                InitialCreate … AddBuildJobFields
  Models/                         CoinRequest, BuildArtifact, PaymentRecord, enums
  Services/Build/                 BuildEngineOptions, BaseTreeProvider,
                                  IGenerationRunner/LibraryGenerationRunner,
                                  BuildWorker (the in-app job scheduler / IHostedService)
  Services/                       IBuildHandoff/FolderBuildHandoff,
                                  IPaymentProvider/FreeDemoPaymentProvider
  Controllers/                    HomeController, CoinsController
  Areas/Admin/                    Dashboard, Orders, Payments, Wallets, Users, Builds
  Views/                          Home (Index/Features/Privacy/Terms), Coins (Submit/Confirm/Index)
```

## Running locally

```powershell
dotnet run --project src/CoinCreatorsWebsite
```

Migrations are applied automatically on startup, so `coincreators.db` is created on first run.
To manage migrations manually:

```powershell
dotnet ef migrations add <Name> --project src/CoinCreatorsWebsite
dotnet ef database update      --project src/CoinCreatorsWebsite
```

## In-app build engine

Coin generation runs **in-process** — there is no external CLI or daily engine. On a confirmed
demo request (or a paid request once payment clears), the request goes to `Queued`; the
`BuildWorker` background service consumes the queue and, per job:

1. Re-assembles the canonical `coincreators-recipe/v1` from the stored form (`RecipeAssembler`).
2. Validates it with the real engine validator (`IRecipeValidationService`).
3. Ensures the base source tree exists (`BaseTreeProvider`) — using a configured local path or
   shallow-cloning it from the configured repo/tag when authorised.
4. Runs the real `GenerationPipeline` (`IGenerationRunner` / `LibraryGenerationRunner`), which
   copies + patches the base tree into a scratch work dir and mines genesis.
5. Zips the generated tree to `BuildOutput:Path/{CoinRequestId}/{binary}-src.zip`, records a
   `BuildArtifact` (90-day `ExpiresUtc` for the demo tier), sets `Ready`, then deletes the
   unzipped work tree (keeping only the zip).

Stuck `Building` jobs are reclaimed to `Queued` and parked as `Failed` after `MaxAttempts`.
The full step log + mined genesis hashes are persisted to `CoinRequest.BuildLog`; failures
carry `LastBuildError`. The **Admin → Builds** page is the operator console (queue, recent
jobs with view-log, per-base tree status, Retry/Re-queue and Prefetch).

The foundry library is wired via an **opt-in dev-switch** in the csproj: when the sibling
`CoinCreators` repo is present on disk, the four generator projects are referenced and
`COINCREATORS_LIB` is defined. When absent, generation cleanly compiles out and jobs fail with
"generation engine not available on this deployment" — the site still builds and runs.

### Which coin families build locally today

- **Bitcoin / PoW (sha256d)** — fully wired. The base tree (`bitcoin v29.1`, from
  `CoinCreators/templates/bases/manifest.json`) is the only documented base; AutoClone fetches
  it on first build.
- **Dash / PIVX / Ravencoin** — no base tree is configured, so those jobs **fail gracefully**
  with `automated build for <base> is not yet available`. To enable a family, add a
  `BuildEngine:BaseTrees` entry keyed by the base name with either a local `Path` or `Repo`+`Tag`
  to auto-clone.

### Disk needs

A cloned base tree (`bitcoin v29.1`) is ~400 MB on disk. Each build copies it into the scratch
work dir, mines genesis (CPU-heavy — keep `MaxConcurrent` at 1), zips it (~14 MB), then deletes
the work copy. Base trees and the work dir live **outside the repo** by default.

## Other seams

- **`IPaymentProvider` / `FreeDemoPaymentProvider`** — demo path always succeeds with a zero
  amount; paid orders go through the receive-only BTC pool (`PaymentMonitor`). Both end with the
  request at `Queued`, which the `BuildWorker` consumes.
- **`IBuildHandoff` / `FolderBuildHandoff`** — still writes the recipe into `BuildIntake:Path` as
  an audit artifact and resolves output paths for downloads, but the `BuildWorker` is now the
  source of truth for completion (it does not depend on the external folder).

## Configuration

`appsettings.json`:

- `ConnectionStrings:DefaultConnection` — `Data Source=coincreators.db;Cache=Shared`
- `BuildIntake:Path` — recipe audit drop folder (default `App_Data/intake`, under the content root)
- `BuildOutput:Path` — artifact folder (default `App_Data/output`, under the content root)
- `BuildEngine` — the in-app engine:
  - `AutoClone` (default `true`) — shallow-clone a missing base tree from its `Repo`+`Tag`.
  - `WorkDir` (default `D:\Claude\_build-work`) — scratch dir (outside the repo).
  - `MaxConcurrent` (default `1`), `PollIntervalSeconds` (`15`),
    `RetryStuckBuildsAfterMinutes` (`30`), `MaxAttempts` (`3`), `DailySweep` (`true`).
  - `BaseTrees` — per-base `{ Path, Repo, Tag, Commit }`; seeded with `Bitcoin` →
    `D:\Claude\_bases\bitcoin-v29.1` from the manifest.
