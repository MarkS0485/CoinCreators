# CoinCreatorsWebsite

Public sales/marketing website and customer portal for the **CoinCreators** coin-foundry
service (JACK org). Customers describe a coin; the existing automated daily build engine
compiles it and the site delivers the result.

This repo is the **core web app**: marketing pages, accounts, a coin-spec submission form,
and a "my coins / download when ready" dashboard over a self-contained SQLite database.
Payment and the demo self-terminate mechanism are deliberately deferred behind clean seams.

## Stack

- **ASP.NET Core 10 MVC** with ASP.NET Core Identity (individual user accounts).
- **EF Core + SQLite** — a single self-contained file DB (`coincreators.db`), no external
  server. One `AppDbContext : IdentityDbContext` holds both Identity and app tables.

## Project layout

```
CoinCreatorsWebsite.sln
src/CoinCreatorsWebsite/
  Program.cs                      Identity, EF Core SQLite, DI, hosted poller
  appsettings.json                connection string + BuildIntake/BuildOutput paths
  Data/AppDbContext.cs            single context (Identity + app tables)
  Data/Migrations/                InitialCreate
  Models/                         CoinRequest, BuildArtifact, PaymentRecord, enums
  Services/                       IBuildHandoff/FolderBuildHandoff,
                                  IPaymentProvider/FreeDemoPaymentProvider,
                                  BuildStatusPoller (IHostedService)
  Controllers/                    HomeController, CoinsController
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

## Seams (built now, providers later)

- **`IBuildHandoff` / `FolderBuildHandoff`** — on a confirmed request, writes a recipe-shaped
  JSON file into `BuildIntake:Path`. The existing daily engine builds it and writes artifacts
  back under `BuildOutput:Path/{CoinRequestId}/`. A `FAILED` marker file signals a failed build.
- **`IPaymentProvider` / `FreeDemoPaymentProvider`** — always succeeds with a zero amount.
  Wiring a real provider (Stripe, etc.) is a single DI swap; the Submit/Confirm UI already
  reserves a clearly-marked payment placeholder block so it slots in without relayout.
- **`BuildStatusPoller` (IHostedService)** — periodically scans `BuildOutput:Path`, flips
  `Queued`/`Building` rows to `Ready` or `Failed`, and records `BuildArtifact` rows with a
  90-day `ExpiresUtc` for the demo tier.

## Configuration

`appsettings.json`:

- `ConnectionStrings:DefaultConnection` — `Data Source=coincreators.db;Cache=Shared`
- `BuildIntake:Path` — recipe drop folder (default `App_Data/intake`, under the content root)
- `BuildOutput:Path` — artifact pickup folder (default `App_Data/output`, under the content root)
