namespace Foundry.Core.Services.Slack;

/// <summary>
/// The low-level Slack Web API surface: ensure a channel exists (returning its id) and post a message to a
/// channel id. Raw <c>HttpClient</c> + System.Text.Json (no SDK). Best-effort: returns null/false and logs
/// on any failure  -  Slack returns HTTP 200 with <c>{ "ok": false, "error": "..." }</c> for logical errors, so
/// the implementation inspects the <c>ok</c> field, not just the status code.
/// </summary>
public interface ISlackClient
{
    /// <summary>True when <c>Slack:Enabled</c> is set and a token resolves  -  i.e. calls will do real HTTP.</summary>
    bool Enabled { get; }

    /// <summary>
    /// Ensure the channel named <paramref name="name"/> exists and return its id. When
    /// <paramref name="autoCreate"/> is true a missing channel is created (a taken name falls back to a
    /// lookup); when false the channel is only looked up. Null when disabled / not found / on failure.
    /// </summary>
    Task<string?> EnsureChannelAsync(string name, bool autoCreate, CancellationToken ct);

    /// <summary>Post a plain-text message to a channel id. False when disabled / on failure.</summary>
    Task<bool> PostMessageAsync(string channelId, string text, CancellationToken ct);
}
