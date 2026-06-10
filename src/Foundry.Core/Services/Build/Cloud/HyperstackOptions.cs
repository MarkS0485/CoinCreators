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

    /// <summary>
    /// The OS image the boxes boot from (the API's <c>image_name</c>). The host is ALWAYS Ubuntu 24.04
    /// (builds run inside a CUDA docker container); the exact provider image NAME is filled in P2 once the
    /// catalogue entry is confirmed — left blank here on purpose so no guessed value is ever sent.
    /// </summary>
    public string ImageName { get; set; } = string.Empty;

    /// <summary>The SSH key (already registered in Hyperstack) to inject — the API's <c>key_name</c>.</summary>
    public string KeyName { get; set; } = string.Empty;

    /// <summary>Whether to assign a floating (public) IP so the box can dial the portal. Default true.</summary>
    public bool AssignFloatingIp { get; set; } = true;

    /// <summary>
    /// The capacity tiers, keyed by tier name (<c>small</c>/<c>medium</c>/<c>large</c>). Each maps a
    /// concurrency capacity (2 / 6 / 12) to an ORDERED candidate chain of provider flavour+region+GPU
    /// entries (primary → fallbacks). The allocator walks the chain, skipping out-of-budget or out-of-stock
    /// candidates. Case-insensitive lookup.
    /// </summary>
    public Dictionary<string, HyperstackTier> Tiers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Hard hourly cost ceiling per box, keyed by job class. The allocator REJECTS any candidate whose
    /// <c>gpuCount × pricePerGpuHour</c> exceeds the cap for the job class (Paid ≤ $2.00, Testing ≤ $0.50).
    /// </summary>
    public BudgetCapsPerHour BudgetCapsPerHour { get; set; } = new();

    /// <summary>
    /// Fallback GPU prices ($/GPU/hr), keyed by GPU name (case-insensitive). Used when the provider is
    /// disabled or the live pricebook call fails, so cost maths is ALWAYS available (incl. under test).
    /// Defaults to the locked figures: RTX-A4000=$0.15, RTX-A6000=$0.50.
    /// </summary>
    public Dictionary<string, decimal> FallbackGpuPrices { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RTX-A4000"] = 0.15m,
        ["RTX-A6000"] = 0.50m,
    };

    /// <summary>How long (seconds) a fetched pricebook is cached in-memory before it is re-fetched.</summary>
    public int PriceBookCacheSeconds { get; set; } = 300;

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

/// <summary>One capacity tier: a concurrency capacity with an ordered candidate chain (primary → fallbacks).</summary>
public sealed class HyperstackTier
{
    /// <summary>
    /// LEGACY single flavour for the tier. Retained for back-compat; the allocator uses <see cref="Candidates"/>.
    /// When <see cref="Candidates"/> is empty and this is set, it is treated as a one-entry chain.
    /// </summary>
    public string FlavorName { get; set; } = string.Empty;

    /// <summary>Concurrent build slots this tier provides (small=2, medium=6, large=12).</summary>
    public int Capacity { get; set; }

    /// <summary>
    /// Ordered candidate flavour+region+GPU entries (primary first, fallbacks after). The allocator tries
    /// each in turn, skipping any that is over-budget for the job class or out of stock.
    /// </summary>
    public List<TierCandidate> Candidates { get; set; } = [];

    /// <summary>The effective candidate chain: <see cref="Candidates"/>, or the legacy <see cref="FlavorName"/> as one entry.</summary>
    public IReadOnlyList<TierCandidate> EffectiveCandidates()
    {
        if (Candidates is { Count: > 0 })
        {
            return Candidates;
        }
        return string.IsNullOrWhiteSpace(FlavorName)
            ? []
            : [new TierCandidate { FlavorName = FlavorName, GpuCount = 1 }];
    }
}

/// <summary>One entry in a tier's candidate chain: a concrete provider flavour, its region, GPU model and count.</summary>
public sealed class TierCandidate
{
    /// <summary>The provider flavour (instance size) to launch (the API's <c>flavor_name</c>), e.g. <c>n3-RTX-A4000x1</c>.</summary>
    public string FlavorName { get; set; } = string.Empty;

    /// <summary>The region this flavour lives in (implied by the GPU: A4000 ⇒ NORWAY-1, A6000 ⇒ CANADA-1).</summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>The GPU model (pricebook key), e.g. <c>RTX-A4000</c> / <c>RTX-A6000</c>.</summary>
    public string Gpu { get; set; } = string.Empty;

    /// <summary>How many GPUs the flavour carries; box hourly cost = <c>GpuCount × pricePerGpuHour</c>.</summary>
    public int GpuCount { get; set; } = 1;
}

/// <summary>
/// The class of work a box is provisioned for, which selects its hourly budget cap. <c>Testing</c> is the
/// "everything else" class (non-paid builds and the weekly fat-box) capped at the lower ceiling.
/// </summary>
public enum BuildJobClass
{
    /// <summary>A paid customer build — the higher budget cap (≤ $2.00/hr per box).</summary>
    Paid,

    /// <summary>Everything else (testing, non-paid, the weekly fat-box) — the lower cap (≤ $0.50/hr per box).</summary>
    Testing,
}

/// <summary>Hard hourly cost ceilings per box, by job class. Money is <c>decimal</c>.</summary>
public sealed class BudgetCapsPerHour
{
    /// <summary>Cap for a paid build box ($/hr). Default $2.00.</summary>
    public decimal Paid { get; set; } = 2.00m;

    /// <summary>Cap for a testing/non-paid box ($/hr). Default $0.50.</summary>
    public decimal Testing { get; set; } = 0.50m;

    /// <summary>The cap for the given job class.</summary>
    public decimal For(BuildJobClass jobClass) => jobClass switch
    {
        BuildJobClass.Paid => Paid,
        _ => Testing,
    };
}
