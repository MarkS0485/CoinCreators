namespace Foundry.Core.Services.Setup;

/// <summary>
/// One go-live readiness check: a stable <paramref name="Key"/>, a human <paramref name="Label"/>, whether it
/// is currently satisfied (<paramref name="Ok"/>), and an optional <paramref name="Detail"/> explaining the gap
/// (or confirming the satisfied state). Carried by <see cref="ReadinessReport"/>.
/// </summary>
public sealed record ReadinessItem(string Key, string Label, bool Ok, string? Detail);

/// <summary>
/// The structured result of a readiness sweep: the per-check <see cref="Items"/> plus <see cref="RequiredMet"/>,
/// the hard-block subset (admin account + business identity + at least one payment pool) the first-run gate
/// insists on before the site can go live.
/// </summary>
public sealed record ReadinessReport(IReadOnlyList<ReadinessItem> Items, bool RequiredMet)
{
    /// <summary>The checks that are NOT yet satisfied  -  the operator's to-do list.</summary>
    public IReadOnlyList<ReadinessItem> Gaps => Items.Where(i => !i.Ok).ToList();
}

/// <summary>
/// Computes go-live readiness as a reusable, structured report. Shared by the boot-time
/// <c>StartupValidator</c> (which logs the gaps as warnings) and the first-run setup wizard + gate
/// (which block on <see cref="ReadinessReport.RequiredMet"/>). Reads the LIVE overlaid options, so it
/// reflects operator edits immediately  -  no restart.
/// </summary>
public interface IReadinessChecks
{
    /// <summary>Run every check and return the structured report.</summary>
    Task<ReadinessReport> EvaluateAsync(CancellationToken ct = default);
}
