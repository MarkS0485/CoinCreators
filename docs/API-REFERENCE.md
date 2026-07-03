# Public API reference

The public surface of the Forge libraries, grouped by project, for developers embedding the engine
(a portal, a custom front end, or a test harness) rather than driving the CLI. All types are .NET 10
C#. Records are immutable; the engine has no external crypto dependency.

The detail is split per project to stay readable:

| Project | Page | What it gives you |
|---------|------|-------------------|
| `Forge.Core` | [api/Core.md](api/Core.md) | The recipe model (`CoinSpec`), loader, validator, generation pipeline, algorithm catalogue, address/base58 solver, diagnostics. |
| `Forge.Genesis` | [api/Genesis.md](api/Genesis.md) | Byte-exact genesis construction, the SHA-256d miner, validated parameters, mined constants, the wire writer. |
| `Forge.Algorithms` | [api/Algorithms.md](api/Algorithms.md) | The PoW algorithm abstraction, managed SHA-256d, the compile-mined stub, descriptors and enums. |
| `Forge.Protocol` | [api/Protocol.md](api/Protocol.md) | The WSS command-channel wire types (envelope, replay guard, frames, JSON options). |

Two more library projects are documented inline elsewhere because they are thin:

- **`Forge.Templates`**  -  `PatchSetEngine` (`ReplaceGlobalOnce`, `ReplaceInRegion`,
  `ReplaceInRegionRegex`; throws `PatchAnchorException` when an anchor is not matched exactly once
  in its region) and `PowLimitFormatter.ToUint256Hex(uint nBits)`. Used by generators; see
  [ARCHITECTURE.md](ARCHITECTURE.md#project-responsibilities).
- **`Forge.Patches` / `Forge.Update`**  -  `TreePatchSet`, `PatchApplier`, `CoinUpdater`; their
  behaviour and exit semantics are covered by [cli.md](cli.md) (`patchset`/`apply`/`update`) and
  summarised in [api/Core.md](api/Core.md#forgepatches--forgeupdate).

A minimal embedding:

```csharp
using Forge.Core;
using Forge.Generators.Pow;

CoinSpec spec = RecipeLoader.Load("recipe.json");
var pipeline = new GenerationPipeline(
    [ new BitcoinPowGenerator(), /* ... other generators ... */ ],
    new AlgorithmCatalogue());
GenerationResult result = pipeline.Run(spec, baseTreePath: "base-bitcoin", outputPath: "out/coin");
if (!result.Success)
    foreach (Diagnostic d in result.Diagnostics) Console.Error.WriteLine(d);
```
