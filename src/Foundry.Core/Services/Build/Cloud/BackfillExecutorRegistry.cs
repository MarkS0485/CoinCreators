using Foundry.Core.Models.Build;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Resolves an <see cref="IBackfillExecutor"/> by <see cref="BackfillKind"/>. Built from all registered
/// executors (a dictionary keyed on <see cref="IBackfillExecutor.Kind"/>); when two executors claim the
/// same kind the LAST registered wins, so a real executor can replace a NoOp stub simply by being registered
/// after it. A kind with no executor at all resolves to null (the scheduler then fails the task gracefully).
/// </summary>
public interface IBackfillExecutorRegistry
{
    /// <summary>The executor for <paramref name="kind"/>, or null when none is registered.</summary>
    IBackfillExecutor? For(BackfillKind kind);
}

/// <summary>Default registry: indexes the injected executors by kind (last-wins).</summary>
public sealed class BackfillExecutorRegistry : IBackfillExecutorRegistry
{
    private readonly Dictionary<BackfillKind, IBackfillExecutor> _byKind = new();

    public BackfillExecutorRegistry(IEnumerable<IBackfillExecutor> executors)
    {
        foreach (var executor in executors)
        {
            _byKind[executor.Kind] = executor; // last registration for a kind wins
        }
    }

    public IBackfillExecutor? For(BackfillKind kind)
        => _byKind.TryGetValue(kind, out var executor) ? executor : null;
}
