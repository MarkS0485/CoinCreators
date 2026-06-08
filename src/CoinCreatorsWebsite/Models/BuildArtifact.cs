namespace CoinCreatorsWebsite.Models;

/// <summary>
/// A file produced by the daily build engine for a <see cref="CoinRequest"/>.
/// The 90-day demo window lives here as metadata (<see cref="ExpiresUtc"/>);
/// enforcement is currently just "link expired" until the baked-in self-terminate
/// version ships.
/// </summary>
public class BuildArtifact
{
    public int Id { get; set; }

    public int CoinRequestId { get; set; }
    public CoinRequest? CoinRequest { get; set; }

    public string FileName { get; set; } = string.Empty;

    /// <summary>Path of the artifact relative to the configured BuildOutput root.</summary>
    public string RelativePath { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>When this artifact's download link expires (90 days for the demo tier).</summary>
    public DateTime? ExpiresUtc { get; set; }
}
