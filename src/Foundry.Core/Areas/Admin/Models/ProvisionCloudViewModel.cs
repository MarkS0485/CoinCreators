namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// The "Order a cloud build server" picker. Lists the configured Hyperstack tiers (small/medium/large/cpu)
/// with capacity, the primary candidate flavour + region, best-effort live availability and a best-effort
/// estimated hourly cost. When the cloud farm is not usable (not compiled in, Hyperstack disabled, or the API
/// key / portal URLs are unset) <see cref="Configured"/> is false and <see cref="MissingItems"/> lists exactly
/// what is missing  -  the view renders a "not configured" panel instead of the order form.
/// </summary>
public sealed record ProvisionCloudViewModel
{
    /// <summary>Whether the cloud build farm is usable right now (compiled in + Hyperstack on + key + portal URLs).</summary>
    public bool Configured { get; init; }

    /// <summary>When not <see cref="Configured"/>, the exact list of what is missing (config keys / env vars).</summary>
    public IReadOnlyList<string> MissingItems { get; init; } = [];

    /// <summary>The selectable tiers, in display order.</summary>
    public IReadOnlyList<ProvisionTierOption> Tiers { get; init; } = [];

    /// <summary>The tier the operator chose to order (bound on POST).</summary>
    public string? Tier { get; init; }
}

/// <summary>One orderable tier as shown on the picker.</summary>
/// <param name="Name">Tier key (<c>small</c>/<c>medium</c>/<c>large</c>/<c>cpu</c>).</param>
/// <param name="Capacity">Concurrent build slots the tier provides.</param>
/// <param name="FlavorName">The primary candidate's provider flavour (e.g. <c>n3-RTX-A4000x1</c>).</param>
/// <param name="Region">The primary candidate's region (A4000=>NORWAY-1, A6000=>CANADA-1).</param>
/// <param name="Gpu">The primary candidate's GPU model, or blank for a CPU-only flavour.</param>
/// <param name="CandidateCount">How many candidates are in the tier's fallback chain.</param>
/// <param name="Availability">Best-effort live stock of the primary candidate ("In stock" / "Out of stock" / "Unknown").</param>
/// <param name="HourlyCost">Best-effort estimated $/hr for the primary candidate.</param>
public sealed record ProvisionTierOption(
    string Name,
    int Capacity,
    string FlavorName,
    string Region,
    string? Gpu,
    int CandidateCount,
    string Availability,
    decimal HourlyCost);
