using System.Text;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
#if FORGE_LIB
using Forge.Core;
using Forge.Generators.Masternode;
using Forge.Generators.Pos;
using Forge.Generators.Pow;
using Forge.Generators.Token;
#endif

namespace Foundry.Core.Services.Build;

/// <summary>The outcome of an in-process coin-generation run.</summary>
public sealed record GenerationOutcome(
    bool Success,
    string? OutputDirectory,
    IReadOnlyList<string> Genesis,
    IReadOnlyList<string> Diagnostics,
    string Log)
{
    public static GenerationOutcome Failed(string message) =>
        new(false, null, Array.Empty<string>(), new[] { message }, message);
}

/// <summary>
/// Runs the real Forge <c>GenerationPipeline</c> in-process: parse the assembled
/// recipe JSON, copy + patch the base source tree into a per-job output directory, and mine
/// genesis. Compiled out (returns a clear failure) when the foundry library is absent.
/// </summary>
public interface IGenerationRunner
{
    /// <summary>True when the foundry library is wired in and generation can actually run.</summary>
    bool EngineAvailable { get; }

    /// <summary>
    /// Generate a coin from <paramref name="recipeJson"/> using the on-disk
    /// <paramref name="baseTreePath"/>, writing the patched tree into <paramref name="outputDirectory"/>.
    /// </summary>
    GenerationOutcome Generate(string recipeJson, string baseTreePath, string outputDirectory);
}

#if FORGE_LIB
/// <summary>Real implementation backed by the Forge foundry library (proven CLI path).</summary>
public sealed class LibraryGenerationRunner(
    NotificationDispatcher notifications,
    ILogger<LibraryGenerationRunner> logger) : IGenerationRunner
{
    public bool EngineAvailable => true;

    public GenerationOutcome Generate(string recipeJson, string baseTreePath, string outputDirectory)
    {
        var log = new StringBuilder();
        try
        {
            log.AppendLine($"Parsing recipe ({recipeJson.Length} chars)...");
            CoinSpec spec = RecipeLoader.Parse(recipeJson);
            log.AppendLine($"Recipe parsed: {spec.Identity.Name} ({spec.Identity.Ticker}), base {spec.Base} {spec.BaseVersion}, algorithm {spec.Algorithm}.");

            // Register EVERY build-proven generator (mirrors Forge.Cli) so the in-app runner can build
            // all the bases BaseCatalog advertises  -  not just the four originals.
            ICoinGenerator[] generators =
            [
                // Pow
                new BitcoinPowGenerator(),
                new LitecoinPowGenerator(),
                new MonacoinPowGenerator(),
                new GroestlcoinPowGenerator(),
                new NamecoinPowGenerator(),
                new DigiBytePowGenerator(),
                new VertcoinPowGenerator(),
                new DogecoinPowGenerator(),
                new EcashPowGenerator(),
                new BitcoinGoldPowGenerator(),
                new FeathercoinPowGenerator(),
                new VergePowGenerator(),
                new PepecoinPowGenerator(),
                new FlorincoinPowGenerator(),
                new KomodoPowGenerator(),
                new MyriadcoinPowGenerator(),
                // Masternode
                new DashMasternodeGenerator(),
                new SyscoinMasternodeGenerator(),
                new ChaincoinMasternodeGenerator(),
                new RaptoreumMasternodeGenerator(),
                // Pos
                new PivxPosGenerator(),
                new ParticlPosGenerator(),
                new PeercoinPosGenerator(),
                new KobocoinPosGenerator(),
                new GalaxyCashPosGenerator(),
                new QtumPosGenerator(),
                new VeilPosGenerator(),
                // Token
                new RavencoinTokenGenerator(),
                new MeowcoinTokenGenerator(),
                new EvrmoreTokenGenerator(),
                new NeoxaTokenGenerator(),
                new FiroTokenGenerator(),
            ];
            var pipeline = new GenerationPipeline(generators, new AlgorithmCatalogue());

            log.AppendLine($"Running pipeline: base tree '{baseTreePath}' -> output '{outputDirectory}'...");
            GenerationResult result = pipeline.Run(spec, baseTreePath, outputDirectory);

            var diagnostics = result.Diagnostics.Select(d => d.ToString()).ToList();
            foreach (var d in diagnostics)
            {
                log.AppendLine("  diag: " + d);
            }

            if (!result.Success)
            {
                log.AppendLine("Generation FAILED.");
                return new GenerationOutcome(false, null, Array.Empty<string>(), diagnostics, log.ToString());
            }

            var genesis = new List<string>();
            if (result.Genesis.Count == 0)
            {
                genesis.Add("genesis: mined by the daemon at build time (compile-and-mine).");
                log.AppendLine("Genesis: mined by the daemon at build time (compile-and-mine).");
            }
            else
            {
                foreach (string network in CoinSpec.NetworkOrder)
                {
                    if (result.Genesis.TryGetValue(network, out var g))
                    {
                        var line = $"{network} {g.BlockHashHex} (nonce {g.Nonce})";
                        genesis.Add(line);
                        log.AppendLine("  genesis " + line);
                    }
                }
            }

            log.AppendLine($"Generation OK: {result.Files.Count} files written.");
            return new GenerationOutcome(true, outputDirectory, genesis, diagnostics, log.ToString());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "In-process generation threw");
            notifications.OpsError(SlackChannelKind.Forge, "In-process generation threw", ex);
            log.AppendLine("EXCEPTION: " + ex.Message);
            return new GenerationOutcome(false, null, Array.Empty<string>(), new[] { ex.Message }, log.ToString());
        }
    }
}
#else
/// <summary>No-op implementation when the foundry library is not present on this deployment.</summary>
public sealed class LibraryGenerationRunner(ILogger<LibraryGenerationRunner> logger) : IGenerationRunner
{
    public bool EngineAvailable => false;

    public GenerationOutcome Generate(string recipeJson, string baseTreePath, string outputDirectory)
    {
        _ = recipeJson;
        _ = baseTreePath;
        _ = outputDirectory;
        const string msg = "generation engine not available on this deployment";
        logger.LogWarning("LibraryGenerationRunner invoked but {Msg}", msg);
        return GenerationOutcome.Failed(msg);
    }
}
#endif
