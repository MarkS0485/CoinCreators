# Migration: `CoinCreators` → `Forge` (for the Foundry website agent)

The coin-foundry library has been renamed **CoinCreators → Forge** (projects, namespaces, CLI binary,
NuGet id, and the GitHub repo). The website (`CoinCreatorsWebsite`, being renamed to **Foundry**)
consumes this library and must be updated to match. **The library side is done; this note lists exactly
what the website needs.** Nothing in the website was changed by the rename author.

## What changed in the library

| Before | After |
|---|---|
| Projects `CoinCreators.*` (Core, Algorithms, Genesis, Templates, Cli, Generators.{Common,Pow,Masternode,Pos,Token}) | `Forge.*` |
| Namespaces `CoinCreators.*` | `Forge.*` |
| Solution `CoinCreators.slnx` | `Forge.slnx` |
| CLI assembly/tool `coincreators` (dll `coincreators.dll`) | `forge` (dll `forge.dll`) |
| NuGet PackageId `Forge.Core` *(default = project name)* | `Forge.Core` |
| GitHub repo `…/CoinCreators.git` | `…/Forge.git` (old URL auto-redirects) |
| Local folder `D:\claude\CoinCreators` | **still `CoinCreators` for now** — see "Lockstep" below |

**Unchanged (do NOT touch):** the recipe schema id **`coincreators-recipe/v1`** is a frozen wire
contract. Recipes, `RecipeAssembler`, and validation need **no change**.

## Website changes required (`CoinCreatorsWebsite.csproj` + glue)

1. **Dev-switch (`.csproj`):**
   - Sibling-dir probe `../CoinCreators/src` → `../Forge/src` (do this together with the local folder
     rename — see Lockstep).
   - Preprocessor constant `COINCREATORS_LIB` → `FORGE_LIB` (and every `#if COINCREATORS_LIB` block).
   - `<ProjectReference>` to `CoinCreators.Core`, `CoinCreators.Generators.{Pow,Masternode,Pos,Token}`
     → the `Forge.*` paths/names.
2. **NuGet fallback:** `<PackageReference Include="CoinCreators.Core" …>` → `Forge.Core`.
3. **Code glue (`Services/Build/LibraryGenerationRunner.cs` and anything under `#if …_LIB`):**
   `using CoinCreators.*;` → `using Forge.*;`. The types are identical (`RecipeLoader`,
   `GenerationPipeline`, the four generators, `CoinSpec`, etc.) — namespace only.

## Lockstep step (folder rename)

The local working folder was intentionally **left as `D:\claude\CoinCreators`** so the website's active
`../CoinCreators/src` dev-switch probe keeps working while you cut over. When you're ready:

1. Rename the folder `D:\claude\CoinCreators` → `D:\claude\Forge`.
2. Apply the dev-switch path change above (`../Forge/src`).
3. On the build box: `~/CoinCreators` → `~/Forge` (the `_scripts/*.sh` already reference `$HOME/Forge`).

Until then the website still builds against the old folder name with the new project/namespace contents
(the ProjectReference *paths* point at `CoinCreators.X.csproj` → update those to `Forge.X.csproj`, but
the *folder* `CoinCreators/` is unchanged).

## Verification after you cut over
- Website builds with the dev-switch on (`FORGE_LIB` defined), generation still runs end-to-end.
- A submitted recipe (schema `coincreators-recipe/v1`) still validates and generates.
