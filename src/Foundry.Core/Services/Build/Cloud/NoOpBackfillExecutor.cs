using Foundry.Core.Models.Build;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// A stub <see cref="IBackfillExecutor"/> for a backfill kind that is registered but NOT YET implemented
/// (<see cref="BackfillKind.BaseTreeRefresh"/> / <see cref="BackfillKind.SmokeMatrix"/> /
/// <see cref="BackfillKind.SpeculativePrebuild"/>). It logs that the kind is not implemented and COMPLETES
/// the task (best-effort, no work, no failure) so the registry is complete and extensible  -  a real executor
/// is dropped in later by replacing the registration for that kind.
/// </summary>
public sealed class NoOpBackfillExecutor(BackfillKind kind, ILogger<NoOpBackfillExecutor> logger) : IBackfillExecutor
{
    public BackfillKind Kind { get; } = kind;

    public Task<BackfillResult> ExecuteAsync(BackfillTask task, CancellationToken ct)
    {
        logger.LogInformation(
            "Backfill kind '{Kind}' is not yet implemented (task {TaskId}); completing as a no-op.", Kind, task.Id);
        return Task.FromResult(BackfillResult.Success($"Backfill kind '{Kind}' not implemented  -  no-op."));
    }
}
