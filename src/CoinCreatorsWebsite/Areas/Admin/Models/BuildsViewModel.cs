using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Areas.Admin.Models;

/// <summary>
/// SCAFFOLD view model for the Builds page: build-relevant orders plus a peek at the
/// configured intake/output folders. Deeper build telemetry is TODO.
/// </summary>
public sealed class BuildsViewModel
{
    public IReadOnlyList<BuildRow> Builds { get; set; } = [];

    public string IntakePath { get; set; } = string.Empty;
    public bool IntakeExists { get; set; }
    public IReadOnlyList<FolderFile> IntakeFiles { get; set; } = [];

    public string OutputPath { get; set; } = string.Empty;
    public bool OutputExists { get; set; }
    public IReadOnlyList<FolderFile> OutputFiles { get; set; } = [];
}

public sealed record BuildRow(
    int Id, string Name, string Ticker, CoinTier Tier, CoinRequestStatus Status,
    DateTime CreatedUtc, string? ArtifactFileName, long? ArtifactSizeBytes);

public sealed record FolderFile(string Name, long SizeBytes, DateTime ModifiedUtc);
