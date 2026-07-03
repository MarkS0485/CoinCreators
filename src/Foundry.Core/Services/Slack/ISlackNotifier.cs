namespace Foundry.Core.Services.Slack;

/// <summary>
/// The high-level ops Slack surface used by the notification writer: route a message to one of the
/// per-concern channels (forge / stack / systems) by KIND, without callers needing channel ids. Resolves
/// each kind to a channel id once (created/looked-up on startup, lazily otherwise) and caches it.
/// Best-effort throughout  -  a Slack failure is logged and dropped, never thrown.
/// </summary>
public interface ISlackNotifier
{
    /// <summary>True when Slack is enabled and a token resolves.</summary>
    bool Enabled { get; }

    /// <summary>
    /// Resolve (create/look-up) the id of every configured channel and cache it. Idempotent and safe to call
    /// concurrently; the startup initializer calls this once, and <see cref="PostAsync"/> calls it lazily.
    /// </summary>
    Task EnsureInitializedAsync(CancellationToken ct);

    /// <summary>Post a message to the channel for <paramref name="kind"/>. Best-effort; returns false on failure.</summary>
    Task<bool> PostAsync(SlackChannelKind kind, string text, CancellationToken ct);
}
