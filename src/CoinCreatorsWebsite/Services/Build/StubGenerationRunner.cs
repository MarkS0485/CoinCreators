using System.Text;

namespace CoinCreatorsWebsite.Services.Build;

/// <summary>
/// Debug/Development stand-in for <see cref="LibraryGenerationRunner"/>. It does NOT run the foundry
/// pipeline — it writes a single placeholder file into the work directory and returns a SUCCESSFUL
/// <see cref="GenerationOutcome"/>. That keeps the full build workflow intact (the BuildWorker still
/// zips the output, records the artifact, and flips the request to Ready) without the cost or
/// machine setup of real generation. The core foundry is proven separately, so faults observed while
/// debugging are website-side implementation, not generation.
/// </summary>
public sealed class StubGenerationRunner(ILogger<StubGenerationRunner> logger) : IGenerationRunner
{
    public bool EngineAvailable => true;

    public GenerationOutcome Generate(string recipeJson, string baseTreePath, string outputDirectory)
    {
        var log = new StringBuilder();
        log.AppendLine("STUB generation (Development): real foundry pipeline is disabled.");
        log.AppendLine($"Recipe length: {recipeJson.Length} chars. Base tree: {baseTreePath}.");

        try
        {
            Directory.CreateDirectory(outputDirectory);
            var marker = Path.Combine(outputDirectory, "DEBUG-STUB.txt");
            File.WriteAllText(marker,
                "This artifact was produced by the Development StubGenerationRunner.\n" +
                "Real coin generation is disabled while debugging; this is a placeholder so the\n" +
                "build/download workflow can be exercised end to end.\n");
            log.AppendLine($"Wrote placeholder: {marker}");
            log.AppendLine("STUB generation OK.");

            logger.LogWarning(
                "StubGenerationRunner produced a placeholder for an in-process build (Development) — " +
                "real generation is disabled.");

            return new GenerationOutcome(
                Success: true,
                OutputDirectory: outputDirectory,
                Genesis: new[] { "genesis: stubbed (Development) — no real chain parameters generated." },
                Diagnostics: Array.Empty<string>(),
                Log: log.ToString());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "StubGenerationRunner failed to write its placeholder");
            log.AppendLine("STUB EXCEPTION: " + ex.Message);
            return GenerationOutcome.Failed(log.ToString());
        }
    }
}
