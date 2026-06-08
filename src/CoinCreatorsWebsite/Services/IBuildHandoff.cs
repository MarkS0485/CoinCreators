using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Services;

/// <summary>An artifact discovered in the build-output folder for a request.</summary>
public record DiscoveredArtifact(string FileName, string RelativePath, long SizeBytes);

/// <summary>
/// Loose, folder-based handoff to the existing daily build engine. The website never
/// invokes the foundry directly: it drops a recipe-shaped JSON file into the configured
/// intake folder, and reads finished artifacts back out of the configured output folder.
/// </summary>
public interface IBuildHandoff
{
    /// <summary>Serialize the spec to a recipe-shaped JSON file in the intake folder.</summary>
    Task QueueAsync(CoinRequest request, CancellationToken ct = default);

    /// <summary>
    /// Enumerate artifacts written for a request under <c>{CoinRequestId}/</c> in the
    /// output folder.
    /// </summary>
    IReadOnlyList<DiscoveredArtifact> DiscoverArtifacts(int coinRequestId);

    /// <summary>True if the build engine signalled a failure for this request.</summary>
    bool HasFailureMarker(int coinRequestId);

    /// <summary>Absolute path on disk for a previously discovered relative artifact path.</summary>
    string ResolveOutputPath(string relativePath);
}
