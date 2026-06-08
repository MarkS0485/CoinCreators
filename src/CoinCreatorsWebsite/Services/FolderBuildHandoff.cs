using System.Text.Json;
using CoinCreatorsWebsite.Models;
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

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _intakePath;
    private readonly string _outputPath;
    private readonly ILogger<FolderBuildHandoff> _logger;

    public FolderBuildHandoff(
        IOptionsMonitor<BuildFolderOptions> options,
        ILogger<FolderBuildHandoff> logger)
    {
        _intakePath = options.Get("BuildIntake").Path;
        _outputPath = options.Get("BuildOutput").Path;
        _logger = logger;
    }

    public async Task QueueAsync(CoinRequest request, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_intakePath);

        var recipe = new
        {
            schema = "coincreators.recipe/v1",
            coinRequestId = request.Id,
            submittedUtc = request.CreatedUtc,
            tier = request.Tier.ToString(),
            coin = new
            {
                name = request.Name,
                ticker = request.Ticker,
                pszTimestamp = request.PszTimestamp,
                algorithm = request.Algorithm,
                genesisRewardSatoshis = request.GenesisRewardSatoshis,
                blockSpacingSeconds = request.BlockSpacingSeconds,
                maxSupply = request.MaxSupply,
                difficultyAlgo = request.DifficultyAlgo,
                specialRewards = request.SpecialRewards,
                randomBlocks = request.RandomBlocks,
                networkPortsJson = request.NetworkPortsJson,
                extraSpecNotes = request.ExtraSpecNotes,
            },
        };

        var file = Path.Combine(_intakePath, $"request-{request.Id}.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(recipe, JsonOptions), ct);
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
