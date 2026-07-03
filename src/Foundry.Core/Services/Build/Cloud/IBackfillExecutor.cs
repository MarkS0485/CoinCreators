using Foundry.Core.Models.Build;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Executes one <see cref="BackfillKind"/> of opportunistic maintenance work. Resolved by
/// <see cref="Kind"/> from the executor registry (a dictionary keyed on kind). An executor must be
/// RESUMABLE: it should honour the incoming <see cref="BackfillTask.CheckpointJson"/>, do bounded work,
/// and return an updated checkpoint in its <see cref="BackfillResult"/> so a cancelled run continues next
/// idle window. It must never throw <see cref="OperationCanceledException"/> as a failure  -  let it
/// propagate so the scheduler releases the lease and keeps the task resumable.
/// </summary>
public interface IBackfillExecutor
{
    /// <summary>The single kind this executor handles.</summary>
    BackfillKind Kind { get; }

    /// <summary>
    /// Run (or continue) the task. Honour <paramref name="ct"/> promptly  -  when cancelled, throw
    /// <see cref="OperationCanceledException"/> (the scheduler keeps the task Running + resumable). Return
    /// success/failure plus an optional updated checkpoint.
    /// </summary>
    Task<BackfillResult> ExecuteAsync(BackfillTask task, CancellationToken ct);
}
