namespace Foundry.Core.Services.Discord;

/// <summary>
/// Singleton holding the resolved PERMANENT server-invite URL (Task 5), so views can surface a
/// "Join our Discord" link without touching the REST client. Populated once at startup by
/// <see cref="DiscordChannelInitializer"/> (best-effort); null until resolved (or when Discord is disabled /
/// the invite couldn't be created), in which case the views hide the link gracefully.
/// </summary>
public sealed class DiscordInvite
{
    private volatile string? _url;

    /// <summary>The permanent <c>https://discord.gg/{code}</c> invite URL, or null when unavailable.</summary>
    public string? Url => _url;

    /// <summary>True when an invite URL is available to surface.</summary>
    public bool HasInvite => !string.IsNullOrWhiteSpace(_url);

    /// <summary>Record the resolved invite URL (called once by the initializer).</summary>
    public void Set(string? url) => _url = url;
}
