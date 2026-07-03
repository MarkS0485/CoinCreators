namespace Foundry.Core.Services.Setup;

/// <summary>
/// The authority on whether first-run setup is complete. Backs the hard gate (which redirects every request
/// to <c>/setup</c> until setup is done) and the self-sealing setup wizard (which 404s once done).
///
/// "Complete" is sticky: once the <c>Setup:Complete</c> flag is written it short-circuits true forever. Before
/// that, <see cref="IsCompleteAsync"/> computes readiness on demand and auto-seals when the required set is met
/// AND an Admin account exists, so an estate seeded entirely from config/env (no wizard run) still unlocks.
/// </summary>
public interface ISetupStateService
{
    /// <summary>
    /// True when first-run setup is complete. Fast path: the cached <c>Setup:Complete</c> flag. Otherwise it
    /// computes <see cref="ReadinessReport.RequiredMet"/> AND ">=1 Admin account exists"; if both hold it writes
    /// <c>Setup:Complete=true</c> and returns true. The complete-state read is a cached boolean once sealed.
    /// </summary>
    Task<bool> IsCompleteAsync(CancellationToken ct = default);

    /// <summary>Persist the <c>Setup:Complete</c> flag (called by the wizard's Finish step), stamped to the user.</summary>
    Task MarkCompleteAsync(string? userId, CancellationToken ct = default);

    /// <summary>True when at least one account holds the Admin role (drives the wizard's post-admin step gating).</summary>
    Task<bool> AnyAdminExistsAsync(CancellationToken ct = default);
}
