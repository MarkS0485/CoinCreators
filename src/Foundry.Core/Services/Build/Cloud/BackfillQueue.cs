using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The opportunistic BACKFILL work queue. Enqueue maintenance tasks, atomically lease the next runnable one
/// to a box's idle window (the same compare-and-set discipline the <c>BuildWorker</c> claim uses), and
/// complete / fail / release them. All operations are resilient to the feature being off: an empty table
/// makes every operation a cheap no-op, and <see cref="RequeueLeasedForAsync"/> releases a torn-down box's
/// in-flight tasks so they are not stranded.
/// </summary>
public interface IBackfillQueue
{
    /// <summary>Enqueue a new <see cref="BackfillStatus.Queued"/> task. Returns the created task.</summary>
    Task<BackfillTask> EnqueueAsync(BackfillKind kind, string? payload = null, int maxAttempts = 3, CancellationToken ct = default);

    /// <summary>
    /// Atomically claim the next runnable task (Queued, or Running with a lapsed lease) for
    /// <paramref name="agentId"/> under a lease of <paramref name="leaseFor"/>, flipping it to Running.
    /// Returns the claimed task, or null when nothing is runnable. The claim is a guarded compare-and-set:
    /// two boxes can never lease the same task because the WHERE clause re-checks claimability in the UPDATE.
    /// </summary>
    Task<BackfillTask?> ClaimNextAsync(string agentId, TimeSpan leaseFor, CancellationToken ct = default);

    /// <summary>Mark a leased task <see cref="BackfillStatus.Completed"/>, persisting an optional final checkpoint and releasing the lease.</summary>
    Task CompleteAsync(int taskId, string? checkpointJson = null, CancellationToken ct = default);

    /// <summary>
    /// Record a failed attempt: increment <see cref="BackfillTask.Attempts"/> and either requeue (back to
    /// <see cref="BackfillStatus.Queued"/>, lease released) when attempts remain, or park
    /// <see cref="BackfillStatus.Failed"/> once <see cref="BackfillTask.MaxAttempts"/> is reached.
    /// </summary>
    Task FailAsync(int taskId, string? error = null, CancellationToken ct = default);

    /// <summary>
    /// Persist a mid-flight resume checkpoint for a Running task and release its lease, leaving it Running so
    /// the next idle window resumes it (used when a run is cancelled, e.g. the box tears down or paid demand preempts).
    /// </summary>
    Task ReleaseLeaseAsync(int taskId, string? checkpointJson = null, CancellationToken ct = default);

    /// <summary>
    /// Release ALL tasks currently leased by <paramref name="agentId"/> (a box being torn down): clear the
    /// lease and flip Running tasks back to Queued so another box can resume them. Idempotent; a no-op when
    /// the box holds nothing.
    /// </summary>
    Task RequeueLeasedForAsync(string agentId, CancellationToken ct = default);
}

/// <summary>Default EF/SQLite-backed <see cref="IBackfillQueue"/>. Uses guarded <c>ExecuteUpdateAsync</c> for atomic lease transitions.</summary>
public sealed class BackfillQueue(AppDbContext db, TimeProvider clock) : IBackfillQueue
{
    public async Task<BackfillTask> EnqueueAsync(
        BackfillKind kind, string? payload = null, int maxAttempts = 3, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var task = new BackfillTask
        {
            Kind = kind,
            Payload = payload,
            Status = BackfillStatus.Queued,
            MaxAttempts = Math.Max(1, maxAttempts),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        db.BackfillTasks.Add(task);
        await db.SaveChangesAsync(ct);
        return task;
    }

    public async Task<BackfillTask?> ClaimNextAsync(string agentId, TimeSpan leaseFor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return null;
        }

        var now = clock.GetUtcNow().UtcDateTime;

        // Runnable = Queued, OR Running with a lapsed lease (its box went away mid-run — reclaimable and resumable).
        var candidate = await db.BackfillTasks
            .Where(t => (t.Status == BackfillStatus.Queued
                         || (t.Status == BackfillStatus.Running
                             && (t.LeaseUntilUtc == null || t.LeaseUntilUtc < now)))
                        && t.Attempts < t.MaxAttempts)
            .OrderBy(t => t.CreatedUtc)
            .Select(t => new { t.Id })
            .FirstOrDefaultAsync(ct);

        if (candidate is null)
        {
            return null;
        }

        var leaseUntil = now.Add(leaseFor);

        // Guarded compare-and-set: only claim while it is STILL runnable. A second box racing us fails here.
        var claimed = await db.BackfillTasks
            .Where(t => t.Id == candidate.Id
                        && (t.Status == BackfillStatus.Queued
                            || (t.Status == BackfillStatus.Running
                                && (t.LeaseUntilUtc == null || t.LeaseUntilUtc < now)))
                        && t.Attempts < t.MaxAttempts)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, BackfillStatus.Running)
                .SetProperty(x => x.ClaimedByAgentId, agentId)
                .SetProperty(x => x.LeaseUntilUtc, leaseUntil)
                .SetProperty(x => x.UpdatedUtc, now), ct);

        if (claimed == 0)
        {
            return null; // lost the race
        }

        return await db.BackfillTasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == candidate.Id, ct);
    }

    public async Task CompleteAsync(int taskId, string? checkpointJson = null, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.BackfillTasks
            .Where(t => t.Id == taskId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, BackfillStatus.Completed)
                .SetProperty(x => x.CheckpointJson, x => checkpointJson ?? x.CheckpointJson)
                .SetProperty(x => x.ClaimedByAgentId, (string?)null)
                .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(x => x.UpdatedUtc, now), ct);
    }

    public async Task FailAsync(int taskId, string? error = null, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        // Read the row to decide requeue-vs-park against MaxAttempts (the attempt count after this failure).
        var task = await db.BackfillTasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return;
        }

        task.Attempts += 1;
        task.Status = task.Attempts >= task.MaxAttempts ? BackfillStatus.Failed : BackfillStatus.Queued;
        task.ClaimedByAgentId = null;
        task.LeaseUntilUtc = null;
        task.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
    }

    public async Task ReleaseLeaseAsync(int taskId, string? checkpointJson = null, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.BackfillTasks
            .Where(t => t.Id == taskId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CheckpointJson, x => checkpointJson ?? x.CheckpointJson)
                .SetProperty(x => x.ClaimedByAgentId, (string?)null)
                .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(x => x.UpdatedUtc, now), ct);
    }

    public async Task RequeueLeasedForAsync(string agentId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;

        // Any task this box is holding (regardless of lease expiry): clear the lease, and resurrect a
        // Running one back to Queued so another box resumes it. Completed/Failed are untouched.
        await db.BackfillTasks
            .Where(t => t.ClaimedByAgentId == agentId
                        && (t.Status == BackfillStatus.Running || t.Status == BackfillStatus.Queued))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, BackfillStatus.Queued)
                .SetProperty(x => x.ClaimedByAgentId, (string?)null)
                .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(x => x.UpdatedUtc, now), ct);
    }
}
