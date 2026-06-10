namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Bound from the <c>Hyperstack</c> config section. Configures the on-demand cloud build-farm provider
/// (NexGen Cloud / Hyperstack infrahub API). DISABLED BY DEFAULT: with <see cref="Enabled"/> false the
/// provisioner makes no HTTP calls — every lifecycle method throws, so the app behaves exactly as today.
///
/// The API key is NEVER stored in config: only the NAME of the environment variable that holds it
/// (<see cref="ApiKeyEnvVar"/>) is configured — the same out-of-band pattern as
/// <c>ForgeAgentConfig.SecretEnvVar</c> and <c>GitHubOptions.TokenEnvVar</c>. The key is read from the
/// environment at call time and never logged.
/// </summary>
public sealed class HyperstackOptions
{
    public const string SectionName = "Hyperstack";

    /// <summary>The infrahub API base URL (trailing slash so relative endpoints append cleanly).</summary>
    public const string DefaultBaseUrl = "https://infrahub-api.nexgencloud.com/v1/";

    /// <summary>
    /// Master switch. Default <c>false</c> — even with everything else filled in, the provisioner stays
    /// inert (no HTTP) until an operator turns it on.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Name of the environment variable holding the Hyperstack API key. The key itself is NEVER stored in
    /// config, never on a command line, never logged. Read at call time.
    /// </summary>
    public string ApiKeyEnvVar { get; set; } = "HYPERSTACK_API_KEY";

    /// <summary>The infrahub API base URL. Defaults to <see cref="DefaultBaseUrl"/>; override only for testing.</summary>
    public string BaseUrl { get; set; } = DefaultBaseUrl;

    /// <summary>The Hyperstack region/environment the boxes are launched in (the API's <c>environment_name</c>).</summary>
    public string EnvironmentName { get; set; } = string.Empty;

    /// <summary>The OS image the boxes boot from (the API's <c>image_name</c>).</summary>
    public string ImageName { get; set; } = string.Empty;

    /// <summary>The SSH key (already registered in Hyperstack) to inject — the API's <c>key_name</c>.</summary>
    public string KeyName { get; set; } = string.Empty;

    /// <summary>Whether to assign a floating (public) IP so the box can dial the portal. Default true.</summary>
    public bool AssignFloatingIp { get; set; } = true;

    /// <summary>
    /// The capacity tiers, keyed by tier name (<c>small</c>/<c>medium</c>/<c>large</c>). Each maps a
    /// provider flavour to a concurrency capacity (2 / 6 / 12). Case-insensitive lookup.
    /// </summary>
    public Dictionary<string, HyperstackTier> Tiers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves the API key from the environment. Returns null (with <paramref name="error"/> set) when the
    /// env var is unset/blank. The key bytes are never logged.
    /// </summary>
    public string? ResolveApiKey(out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(ApiKeyEnvVar))
        {
            error = "no ApiKeyEnvVar configured";
            return null;
        }

        var raw = Environment.GetEnvironmentVariable(ApiKeyEnvVar);
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"API key env var '{ApiKeyEnvVar}' is not set";
            return null;
        }

        return raw.Trim();
    }

    /// <summary>Case-insensitive lookup of a tier by name; null if not configured.</summary>
    public HyperstackTier? FindTier(string? tier)
    {
        if (string.IsNullOrWhiteSpace(tier))
        {
            return null;
        }
        return Tiers.TryGetValue(tier, out var t) ? t : null;
    }
}

/// <summary>One capacity tier: a provider flavour mapped to a concurrency capacity.</summary>
public sealed class HyperstackTier
{
    /// <summary>The provider flavour (instance size) to launch for this tier (the API's <c>flavor_name</c>).</summary>
    public string FlavorName { get; set; } = string.Empty;

    /// <summary>Concurrent build slots this tier provides (small=2, medium=6, large=12).</summary>
    public int Capacity { get; set; }
}
