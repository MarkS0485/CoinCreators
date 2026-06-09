using System.Text.Json;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Recipe;
using CoinCreatorsWebsite.Services.Recipe;
using Microsoft.Extensions.Options;

// IOptionsMonitor is used to read the named BuildIntake/BuildOutput option sections.

namespace CoinCreatorsWebsite.Services;

/// <summary>Bound from the <c>BuildIntake</c> / <c>BuildOutput</c> config sections.</summary>
public sealed class BuildFolderOptions
{
    public string Path { get; set; } = string.Empty;
}

/// <summary>
/// Folder-convention implementation of <see cref="IBuildHandoff"/>. Writes a
/// recipe-shaped JSON file into <c>BuildIntake:Path</c> and reads artifacts back from
/// <c>BuildOutput:Path</c> under <c>{CoinRequestId}/</c>. A build failure is signalled
/// by a <c>FAILED</c> marker file in the request's output sub-folder.
/// </summary>
public sealed class FolderBuildHandoff : IBuildHandoff
{
    public const string FailureMarkerName = "FAILED";

    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _intakePath;
    private readonly string _outputPath;
    private readonly RecipeAssembler _assembler;
    private readonly ILogger<FolderBuildHandoff> _logger;

    public FolderBuildHandoff(
        IOptionsMonitor<BuildFolderOptions> options,
        RecipeAssembler assembler,
        ILogger<FolderBuildHandoff> logger)
    {
        _intakePath = options.Get("BuildIntake").Path;
        _outputPath = options.Get("BuildOutput").Path;
        _assembler = assembler;
        _logger = logger;
    }

    public async Task QueueAsync(CoinRequest request, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_intakePath);

        // The full recipe was captured on submit as RecipeJson (a CoinRecipeForm). Re-hydrate it and
        // emit the canonical coincreators-recipe/v1 the build engine consumes via the assembler.
        var form = string.IsNullOrWhiteSpace(request.RecipeJson)
            ? new CoinRecipeForm()
            : JsonSerializer.Deserialize<CoinRecipeForm>(request.RecipeJson, RecipeFormJson) ?? new CoinRecipeForm();

        var recipeJson = _assembler.BuildJson(form);

        var file = Path.Combine(_intakePath, $"request-{request.Id}.json");
        await File.WriteAllTextAsync(file, recipeJson, ct);
        _logger.LogInformation("Wrote build recipe for request {RequestId} to {File}", request.Id, file);
    }

    public IReadOnlyList<DiscoveredArtifact> DiscoverArtifacts(int coinRequestId)
    {
        var dir = Path.Combine(_outputPath, coinRequestId.ToString());
        if (!Directory.Exists(dir))
        {
            return Array.Empty<DiscoveredArtifact>();
        }

        var results = new List<DiscoveredArtifact>();
        foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(path);
            if (string.Equals(name, FailureMarkerName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var info = new FileInfo(path);
            var rel = Path.GetRelativePath(_outputPath, path).Replace('\\', '/');
            results.Add(new DiscoveredArtifact(name, rel, info.Length));
        }

        return results;
    }

    public bool HasFailureMarker(int coinRequestId)
    {
        var marker = Path.Combine(_outputPath, coinRequestId.ToString(), FailureMarkerName);
        return File.Exists(marker);
    }

    public string ResolveOutputPath(string relativePath)
        => Path.GetFullPath(Path.Combine(_outputPath, relativePath));
}
