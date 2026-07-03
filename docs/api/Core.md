# API  -  `Forge.Core`

The recipe model, loading, validation, the generation pipeline, the algorithm catalogue, and the
address-prefix solver. Namespace `Forge.Core`. Source: `src/Forge.Core/`.

Back to the [API index](../API-REFERENCE.md).

---

## The recipe model  -  `CoinSpec` (`CoinSpec.cs`)

```csharp
public sealed record CoinSpec(
    CoinIdentity Identity, BaseChain Base, string BaseVersion, string Algorithm,
    long GenesisRewardSatoshis, IReadOnlyDictionary<string, NetworkSpec> Networks,
    BrandingSpec? Branding = null, EconomicsSpec? Economics = null,
    DifficultySpec? Difficulty = null, CheckpointingSpec? Checkpointing = null,
    RewardsSpec? Rewards = null);
```

- `static IReadOnlyList<string> NetworkOrder`  -  `["main","testnet","regtest"]`, the canonical order.
- `ResolvedBranding ResolveBranding()`  -  layers `Branding` overrides onto values derived from `Identity`.

Sub-records (one-to-one with the recipe JSON  -  see [RECIPE-REFERENCE.md](../RECIPE-REFERENCE.md)):

| Type | Members |
|------|---------|
| `CoinIdentity` | `Name`, `Ticker`, `PszTimestamp` (<= 90 ASCII bytes), `GenesisPubKeyHex` (130 hex, `04`-prefixed). |
| `NetworkSpec` | `NTime` (uint), `NBits` (hex string), `MagicBytes` (8 hex), `P2pPort`, `RpcPort` (1..65535), `Bech32Hrp`, `PubkeyAddressPrefix`, `ScriptAddressPrefix`, `SecretKeyPrefix` (0..255), `SeedNodes?`. Helpers: `Seeds` (non-null view), `ParseNBits()->uint`, `ParseMagicBytes()->byte[4]`. |
| `BrandingSpec` | All-optional: `BinaryName?`, `BrandName?`, `ConfFileName?`, `DataDirUnix?`, `DataDirOther?`. |
| `ResolvedBranding` | Resolved (all non-empty): `BinaryName`, `BrandName`, `ConfFileName`, `DataDirUnix`, `DataDirOther`. `static From(identity, overrides)`, `static DeriveBinaryName(name)`. |
| `EconomicsSpec` | `BlockTargetSpacingSeconds?`, `SubsidyHalvingIntervalBlocks?`, `InitialBlockRewardSatoshis?`, `MaxMoneySatoshis?` (all nullable; null = keep base value). |
| `DifficultySpec` | `PowTargetTimespanSeconds?`, `AllowMinDifficultyBlocks?`, `NoRetargeting?`. |
| `CheckpointingSpec` | `Static` (`IReadOnlyList<CheckpointSpec>`), `MaxReorgDepth?`. |
| `CheckpointSpec` | `Height` (int), `Hash` (64 hex). |
| `RewardsSpec` | `Lottery?`. |
| `LotterySpec` | `Enabled` (default false), `OneIn` (default 100), `BonusMultiplier` (default 10). |

---

## Enums (`Enums.cs`)

- `CoinFamily`  -  `Pow`, `Masternode`, `Pos`, `Token`.
- `BaseChain`  -  `Bitcoin`, `Litecoin`, `Dash`, `Pivx`, `Ravencoin`, `Elements`, then the candidate
  bases `Groestlcoin`, `Namecoin`, `DigiByte`, `Syscoin`, `Particl`, `Vertcoin`, `Monacoin`,
  `Dogecoin`, `Ecash`, `BitcoinGold`, `Feathercoin`, `Verge`, `Pepecoin`, `Peercoin`, `Florincoin`,
  `Komodo`, `Myriadcoin` (23 values; `Elements` has no generator yet).
- `DiagnosticSeverity`  -  `Info`, `Warning`, `Error`.

---

## Loading  -  `RecipeLoader` (`RecipeLoader.cs`)

```csharp
public static CoinSpec Parse(string json);   // lenient JSON: // comments + trailing commas
public static CoinSpec Load(string path);     // read file then Parse
```

Resolves the ergonomic address aliases: a network's `pubkeyLeadingChar` / `scriptLeadingChar`
(single char) is solved to a version byte via `AddressPrefixSolver`; a single char that is not
chain-achievable throws `FormatException`. Otherwise the numeric `pubkeyAddressPrefix` /
`scriptAddressPrefix` is read.

---

## Validation  -  `RecipeValidator` (`RecipeValidator.cs`)

```csharp
public static IReadOnlyList<Diagnostic> Validate(CoinSpec spec);
```

Exhaustive  -  returns **all** problems (empty list = valid). The full rule table is in
[RECIPE-REFERENCE.md](../RECIPE-REFERENCE.md#validation-rules).

## Diagnostics  -  `Diagnostic` (`Diagnostic.cs`)

```csharp
public sealed record Diagnostic(DiagnosticSeverity Severity, string Code, string Message);
//  Error(code,msg) / Warning(code,msg) / Info(code,msg)
//  ToString() => "SEVERITY code: message"
```

---

## Generation  -  `GenerationPipeline` & `ICoinGenerator` (`GenerationPipeline.cs`, `ICoinGenerator.cs`)

```csharp
public sealed class GenerationPipeline
{
    public GenerationPipeline(IEnumerable<ICoinGenerator> generators, IAlgorithmCatalogue algorithms);
    public GenerationResult Run(CoinSpec spec, string baseTreePath, string outputPath);
}
```

`Run` validates (errors -> fail with diagnostics, no files), resolves the algorithm
(unknown -> fail), picks the first generator with `Base == spec.Base && CanGenerate(spec)`, then
generates into `outputPath`.

```csharp
public interface ICoinGenerator
{
    CoinFamily Family { get; }
    BaseChain Base { get; }
    bool CanGenerate(CoinSpec spec);
    GenerationResult Generate(CoinSpec spec, GenerationContext context);
}

public sealed record GenerationContext(string BaseTreePath, string OutputPath, IHashAlgorithm Algorithm);
public sealed record GeneratedFile(string RelativePath, string Note);
public sealed record GenerationResult(
    bool Success, IReadOnlyList<GeneratedFile> Files, IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyDictionary<string, GenesisConstants> Genesis);  // Genesis empty for daemon-mined bases
```

The concrete generators live in `Forge.Generators.{Pow,Masternode,Pos,Token}`  -  see
[coin-types.md](../coin-types.md). The CLI/agent register all 22.

---

## Algorithm catalogue  -  `AlgorithmCatalogue` (`AlgorithmCatalogue.cs`)

```csharp
public interface IAlgorithmCatalogue
{
    bool Contains(string algorithmId);
    IHashAlgorithm Resolve(string algorithmId);   // throws KeyNotFoundException if unknown
    IReadOnlyList<AlgoDescriptor> Descriptors { get; }
}
public sealed class AlgorithmCatalogue : IAlgorithmCatalogue { public AlgorithmCatalogue(); }
```

Registers 19 ids (case-insensitive): `sha256d` (managed) + 18 compile-mined. See
[coin-types.md](../coin-types.md#algorithm-catalogue).

---

## Address prefixes  -  `AddressPrefixSolver` & `Base58Check`

`AddressPrefixSolver` (`AddressPrefixSolver.cs`):

```csharp
public readonly record struct Solution(byte VersionByte, bool Found, bool Stable);
public static Solution Solve(char leading);          // stable across 13 sample hashes
public static char? StableLeadingChar(byte versionByte);
```

`Base58Check` (`Base58Check.cs`):

```csharp
public static string Encode(byte[] data);                  // raw base58, leading-zero -> '1'
public static string Encode(byte versionByte, byte[] payload);  // version + 4-byte SHA-256d checksum
```

---

## `Forge.Patches` / `Forge.Update`

Decoupled diff/update machinery (namespaces `Forge.Patches`, `Forge.Update`):

- `TreePatchSet.Create(baseRoot, coinRoot, IEnumerable<PatchEntry>)` and
  `TreePatchSet.CreateFullTree(baseRoot, coinRoot)` -> a unified-diff `.patch` string (skips
  `.git`/`build`/`bin`/`obj`/`.libs`/`depends`).
- `PatchEntry(string RelativePath, PatchEntryKind Kind)`; `PatchEntryKind` = `Modified` / `Added`.
- `PatchApplier.Apply(patchText, targetRoot, writeFiles = true)` -> `ApplyResult(bool Success,
  IReadOnlyList<FileApply> Files)`; `FileApply(Path, Applied, HunksApplied, HunksRejected, Reason?)`.
  Hunks located by context with a <= 50,000-line offset window; path-escape guarded; a file is
  written only if all its hunks apply.
- `CoinUpdater(GenerationPipeline)` with `Update(spec, newBaseTreePath, outputPath,
  previousBaseTreePath?)` -> `UpdateOutcome(Status, Patch, UpstreamChangedFiles, Genesis,
  Diagnostics)`; `UpdateStatus` = `Updated` / `UpToDate` / `BlockedOnUpstream` / `Failed`;
  `UpdateOutcome.Producible` is true for `Updated`/`UpToDate`.

Behaviour and exit semantics: [cli.md](../cli.md) (`patchset` / `apply` / `update`).
