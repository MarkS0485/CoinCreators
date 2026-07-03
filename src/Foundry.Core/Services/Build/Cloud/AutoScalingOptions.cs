namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Bound from the <c>AutoScaling</c> config section. Configures the <see cref="FarmScaler"/>  -  the
/// autoscaling state machine that grows/shrinks the on-demand cloud build farm in response to the queued
/// build backlog.
///
/// INERT BY DEFAULT: with <see cref="Enabled"/> false (the default) the scaler does NOTHING every cycle  -
/// it provisions nothing and terminates nothing. It is also gated behind <c>Hyperstack:Enabled</c>: BOTH
/// flags must be true before any provider call is made. With the defaults it is registered as a hosted
/// service but every cycle is a no-op, so the app behaves exactly as today.
/// </summary>
public sealed class AutoScalingOptions
{
    public const string SectionName = "AutoScaling";

    /// <summary>
    /// Master switch. Default <c>false</c>  -  even with Hyperstack enabled the scaler stays inert (no
    /// provision, no terminate) until an operator turns it on.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>How often the scaler evaluates the farm (seconds). Default 45; clamped to a 15s minimum.</summary>
    public int PollIntervalSeconds { get; set; } = 45;

    /// <summary>
    /// Minimum paid lifetime of a cloud box (minutes) before the scaler may terminate it. A box is NEVER
    /// torn down before this floor elapses (cloud boxes are billed by the hour, so we get the value we paid
    /// for). Default 60.
    /// </summary>
    public int MinLifetimeMinutes { get; set; } = 60;

    /// <summary>
    /// The hard ceiling on the number of concurrently-provisioned cloud boxes the scaler will run. Default 2.
    /// The scaler never provisions an ADDITIONAL box beyond this count.
    /// </summary>
    public int MaxBoxes { get; set; } = 2;

    /// <summary>
    /// The ordered tier ladder the scaler climbs, smallest first. <c>TierOrder[0]</c> is the tier a brand-new
    /// or additional box is provisioned at; a full box below the top is drain-and-replaced by the NEXT tier up.
    /// </summary>
    public List<string> TierOrder { get; set; } = ["small", "medium", "large"];

    /// <summary>The poll interval as a clamped <see cref="TimeSpan"/> (15s floor).</summary>
    public TimeSpan PollInterval => TimeSpan.FromSeconds(Math.Max(15, PollIntervalSeconds));

    /// <summary>The minimum box lifetime as a <see cref="TimeSpan"/> (never negative).</summary>
    public TimeSpan MinLifetime => TimeSpan.FromMinutes(Math.Max(0, MinLifetimeMinutes));

    /// <summary>The smallest tier (the entry point of the ladder), or <c>small</c> when none configured.</summary>
    public string SmallestTier => TierOrder is { Count: > 0 } ? TierOrder[0] : "small";

    /// <summary>The largest tier (the top of the ladder), or <c>small</c> when none configured.</summary>
    public string LargestTier => TierOrder is { Count: > 0 } ? TierOrder[^1] : "small";

    /// <summary>
    /// The next tier up the ladder from <paramref name="tier"/>, or null when <paramref name="tier"/> is the
    /// largest (or not on the ladder). Case-insensitive.
    /// </summary>
    public string? NextTierUp(string? tier)
    {
        if (string.IsNullOrWhiteSpace(tier) || TierOrder is not { Count: > 0 })
        {
            return null;
        }
        var idx = TierOrder.FindIndex(t => string.Equals(t, tier, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || idx >= TierOrder.Count - 1)
        {
            return null;
        }
        return TierOrder[idx + 1];
    }

    /// <summary>True when <paramref name="tier"/> is the largest tier on the ladder. Case-insensitive.</summary>
    public bool IsLargestTier(string? tier)
        => !string.IsNullOrWhiteSpace(tier)
           && string.Equals(tier, LargestTier, StringComparison.OrdinalIgnoreCase);
}
