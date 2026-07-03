using System.Collections.Concurrent;
using Forge.Protocol;

namespace Foundry.Core.Services.Diagnostics;

/// <summary>
/// The singleton <see cref="IWorkerHeartbeatRegistry"/> implementation: a
/// <see cref="ConcurrentDictionary{TKey,TValue}"/> of worker name -> <see cref="WorkerStatus"/>. Each worker's
/// holder is created on first contact and mutated in place under a per-holder lock so concurrent
/// <see cref="Beat"/>/<see cref="Error"/> calls from the same worker (it should only be one, but lanes may
/// share a name) stay consistent. <see cref="Snapshot"/> returns shallow copies so the reader is never racing
/// a writer mid-update.
/// </summary>
public sealed class WorkerHeartbeatRegistry : IWorkerHeartbeatRegistry
{
    private readonly ConcurrentDictionary<string, Holder> _workers = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public void Beat(string name, string status, string? category = null, HostMetricsSample? metrics = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        var holder = _workers.GetOrAdd(name, n => new Holder(n));
        lock (holder.Sync)
        {
            holder.LastTickUtc = DateTime.UtcNow;
            holder.LastStatus = status;
            holder.TickCount++;
            // Only overwrite category/metrics when supplied, so a metric-less beat never wipes a prior sample.
            if (category is not null) holder.Category = category;
            if (metrics is not null) holder.Metrics = metrics;
        }
    }

    /// <inheritdoc />
    public void Error(string name, string message)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        var holder = _workers.GetOrAdd(name, n => new Holder(n));
        lock (holder.Sync)
        {
            holder.LastError = message;
            holder.LastErrorUtc = DateTime.UtcNow;
        }
    }

    /// <inheritdoc />
    public IReadOnlyCollection<WorkerStatus> Snapshot()
    {
        var list = new List<WorkerStatus>(_workers.Count);
        foreach (var holder in _workers.Values)
        {
            lock (holder.Sync)
            {
                list.Add(new WorkerStatus
                {
                    Name = holder.Name,
                    Category = holder.Category,
                    Metrics = holder.Metrics,
                    LastTickUtc = holder.LastTickUtc,
                    LastStatus = holder.LastStatus,
                    LastError = holder.LastError,
                    LastErrorUtc = holder.LastErrorUtc,
                    TickCount = holder.TickCount,
                });
            }
        }
        return list;
    }

    /// <summary>The mutable per-worker holder kept in the dictionary, guarded by its own lock object.</summary>
    private sealed class Holder(string name)
    {
        public object Sync { get; } = new();
        public string Name { get; } = name;
        public string? Category { get; set; }
        public HostMetricsSample? Metrics { get; set; }
        public DateTime? LastTickUtc { get; set; }
        public string? LastStatus { get; set; }
        public string? LastError { get; set; }
        public DateTime? LastErrorUtc { get; set; }
        public long TickCount { get; set; }
    }
}
