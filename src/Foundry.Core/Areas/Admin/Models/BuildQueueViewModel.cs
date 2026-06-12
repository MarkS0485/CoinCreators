using Foundry.Core.Models;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// One row in the live build queue board: the coin request's status, identity, attempt count and timings,
/// plus its last error (the per-job build log itself is fetched lazily via <c>BuildQueue/Log</c> so the queue
/// stays a lean one-row-per-job grid).
/// </summary>
/// <param name="Id">The coin request id.</param>
/// <param name="Name">The coin name.</param>
/// <param name="Ticker">The coin ticker.</param>
/// <param name="Tier">The build tier.</param>
/// <param name="Status">The current build status.</param>
/// <param name="Attempts">How many build attempts have run.</param>
/// <param name="CreatedUtc">When the request was created (queue position basis).</param>
/// <param name="StartedUtc">When the current/last build started, or null.</param>
/// <param name="FinishedUtc">When the build finished, or null.</param>
/// <param name="LastError">The last build error, or null.</param>
/// <param name="HasLog">Whether a per-job build log is available to expand.</param>
public sealed record BuildQueueRow(
    int Id,
    string Name,
    string Ticker,
    CoinTier Tier,
    CoinRequestStatus Status,
    int Attempts,
    DateTime CreatedUtc,
    DateTime? StartedUtc,
    DateTime? FinishedUtc,
    string? LastError,
    bool HasLog);

/// <summary>
/// The live build-queue view: the active jobs (Queued / Building, oldest first) and a window of
/// recently-finished jobs (Ready / Failed, newest first), so an operator sees what is running and what just
/// happened on one auto-refreshing page.
/// </summary>
/// <param name="Active">Queued + Building jobs, oldest first.</param>
/// <param name="Recent">Recently finished jobs (Ready / Failed), newest first.</param>
public sealed record BuildQueueViewModel(
    IReadOnlyList<BuildQueueRow> Active,
    IReadOnlyList<BuildQueueRow> Recent);
