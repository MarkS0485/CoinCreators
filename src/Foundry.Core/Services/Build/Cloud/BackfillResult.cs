namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The outcome of one <see cref="IBackfillExecutor.ExecuteAsync"/> run. An executor returns success/failure
/// plus, optionally, an updated resume checkpoint (so a partially-done, cancelled job continues next idle
/// window instead of restarting). A failure message is surfaced into the scheduler log.
/// </summary>
/// <param name="Succeeded">True when the task finished its work this run.</param>
/// <param name="CheckpointJson">An updated resume checkpoint to persist, or null to leave it unchanged.</param>
/// <param name="Message">Optional human-readable detail (logged; on failure, the reason).</param>
public sealed record BackfillResult(bool Succeeded, string? CheckpointJson = null, string? Message = null)
{
    /// <summary>A successful completion with no checkpoint change.</summary>
    public static BackfillResult Success(string? message = null) => new(true, null, message);

    /// <summary>A failure carrying a reason (the task is requeued/parked per its attempts).</summary>
    public static BackfillResult Failure(string message) => new(false, null, message);
}
