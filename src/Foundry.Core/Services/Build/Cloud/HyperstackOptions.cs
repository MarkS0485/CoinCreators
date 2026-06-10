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

    /// <summary>
    /// GLOBAL fallback Hyperstack environment (the API's <c>environment_name</c>), used only when no
    /// per-region entry in <see cref="RegionDefaults"/> matches the chosen candidate's region. Per-region
    /// values are authoritative (A4000⇒NORWAY-1, A6000⇒CANADA-1); this stays for back-compat.
    /// </summary>
    public string EnvironmentName { get; set; } = string.Empty;

    /// <summary>
    /// The OS image the boxes boot from (the API's <c>image_name</c>). The host is ALWAYS Ubuntu 24.04 with
    /// NVIDIA driver + CUDA + Docker preinstalled; the same image serves both regions. Acts as the global
    /// fallback when a region entry omits its own <see cref="HyperstackRegionDefault.ImageName"/>.
    /// </summary>
    public string ImageName { get; set; } = string.Empty;

    /// <summary>
    /// GLOBAL fallback SSH key (the API's <c>key_name</c>), used only when no per-region entry matches. The
    /// per-region keypair (NORWAY-1⇒"Norway", CANADA-1⇒"canada") is authoritative; this stays for back-compat.
    /// </summary>
    public string KeyName { get; set; } = string.Empty;

    /// <summary>
    /// Per-region environment + keypair, keyed by region name (case-insensitive). The region a box lands in
    /// is implied by the candidate's GPU (A4000⇒NORWAY-1, A6000⇒CANADA-1), so the provisioner derives
    /// <c>environment_name</c> + <c>key_name</c> from the SPEC's region rather than a single global value.
    /// When a region is absent here (or this map is empty) the provisioner falls back to the global
    /// <see cref="EnvironmentName"/> / <see cref="KeyName"/> — preserving the original single-environment behaviour.
    /// </summary>
    public Dictionary<string, HyperstackRegionDefault> RegionDefaults { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Resolve the per-region environment, keypair and image for a box landing in <paramref name="region"/>.
    /// Falls back to the global <see cref="EnvironmentName"/> / <see cref="KeyName"/> / <see cref="ImageName"/>
    /// for any value a region entry does not override (and for an unknown/blank region entirely). A region
    /// entry's own <see cref="HyperstackRegionDefault.ImageName"/> wins when set, else the global image.
    /// </summary>
    public (string Environment, string Key, string Image) ResolveRegion(string? region)
    {
        var image = ImageName;
        var environment = EnvironmentName;
        var key = KeyName;

        if (!string.IsNullOrWhiteSpace(region)
            && RegionDefaults.TryGetValue(region.Trim(), out var rd)
            && rd is not null)
        {
            if (!string.IsNullOrWhiteSpace(rd.EnvironmentName))
            {
                environment = rd.EnvironmentName;
            }
            if (!string.IsNullOrWhiteSpace(rd.KeyName))
            {
                key = rd.KeyName;
            }
            if (!string.IsNullOrWhiteSpace(rd.ImageName))
            {
                image = rd.ImageName;
            }
        }

        return (environment, key, image);
    }

    /// <summary>
    /// Whether to FORCE a floating (public) IP on every box. Default <c>false</c> — boxes are NAT-only: the
    /// agent only needs OUTBOUND connectivity (dial the portal WSS, fetch signed artifacts, clone repos) and
    /// needs no inbound in steady state. A floating IP is only required for break-glass SSH (see
    /// <see cref="BreakGlassSsh"/>) — enabling that forces a floating IP on regardless of this flag.
    /// NOTE: flip this to <c>true</c> if the provider/region lacks default egress for private VMs (i.e. a
    /// NAT-only box cannot reach the internet) — then every box needs a public IP merely to dial out.
    /// See <see cref="EffectiveAssignFloatingIp"/> for the value actually sent on create.
    /// </summary>
    public bool AssignFloatingIp { get; set; }

    /// <summary>
    /// Locked-down break-glass SSH: OFF by default. When enabled with a valid <see cref="BreakGlassSshOptions.AllowedCidr"/>
    /// the provisioner forces a floating IP on the box and, after create, posts a single port-22 ingress
    /// security-group rule scoped to that CIDR. NEVER opens 22 to the world unless
    /// <see cref="BreakGlassSshOptions.AllowAnySshSource"/> is explicitly set.
    /// </summary>
    public BreakGlassSshOptions BreakGlassSsh { get; set; } = new();

    /// <summary>
    /// The floating-IP value actually sent as <c>assign_floating_ip</c> on create: <see cref="AssignFloatingIp"/>
    /// OR (break-glass SSH enabled AND a non-blank <see cref="BreakGlassSshOptions.AllowedCidr"/>). Enabling
    /// break-glass SSH forces a floating IP on, because inbound SSH needs a public IP to reach.
    /// </summary>
    public bool EffectiveAssignFloatingIp
        => AssignFloatingIp
           || (BreakGlassSsh is { Enabled: true } bg && !string.IsNullOrWhiteSpace(bg.AllowedCidr));

    /// <summary>
    /// The capacity tiers, keyed by tier name (<c>small</c>/<c>medium</c>/<c>large</c>). Each maps a
    /// concurrency capacity (2 / 6 / 12) to an ORDERED candidate chain of provider flavour+region+GPU
    /// entries (primary → fallbacks). The allocator walks the chain, skipping out-of-budget or out-of-stock
    /// candidates. Case-insensitive lookup.
    /// </summary>
    public Dictionary<string, HyperstackTier> Tiers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Hard hourly cost ceiling per box, keyed by job class. The allocator REJECTS any candidate whose computed
    /// hourly cost exceeds the cap for the job class (Paid ≤ $2.00, Testing ≤ $0.50). The cost is computed by the
    /// two-model calc: a GPU flavour costs <c>gpuCount × pricePerGpuHour</c>; a CPU-only flavour costs
    /// <c>cpu × vCPU-rate + ram × RAM-rate + disk × storage-rate</c>.
    /// </summary>
    public BudgetCapsPerHour BudgetCapsPerHour { get; set; } = new();

    /// <summary>
    /// Fallback GPU prices ($/GPU/hr), keyed by GPU name (case-insensitive). Used when the provider is
    /// disabled or the live pricebook call fails, so cost maths is ALWAYS available (incl. under test).
    /// Defaults to the locked figures: RTX-A4000=$0.15, RTX-A6000=$0.50, RTX-A6000-spot=$0.40 (reclaimable).
    /// </summary>
    public Dictionary<string, decimal> FallbackGpuPrices { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RTX-A4000"] = 0.15m,
        ["RTX-A6000"] = 0.50m,
        ["RTX-A6000-spot"] = 0.40m,
    };

    /// <summary>
    /// Fallback CPU-only metered rates, used when the provider is disabled or the live pricebook call fails so the
    /// two-model cost maths is ALWAYS available offline/inert (incl. under test). On the live pricebook these come
    /// from the entries named <c>vCPU (cpu-only-flavors)</c> / <c>RAM (cpu-only-flavors)</c> /
    /// <c>hypervisor-local-storage (cpu-only-flavors)</c>. Defaults to the locked figures.
    /// </summary>
    public CpuOnlyRatesPerHour FallbackCpuOnlyRates { get; set; } = new();

    /// <summary>How long (seconds) a fetched pricebook is cached in-memory before it is re-fetched.</summary>
    public int PriceBookCacheSeconds { get; set; } = 300;

    /// <summary>
    /// The portal's Forge agent WSS endpoint a provisioned box dials (<c>FORGE_PORTAL_URL</c> in the box's
    /// agent env). Blank until set for the first live run; must be a <c>wss://…</c> URL.
    /// </summary>
    public string PortalWssUrl { get; set; } = string.Empty;

    /// <summary>
    /// The portal's PUBLIC base URL (e.g. <c>https://foundry.example</c>) the box fetches artifacts from. The
    /// provisioner mints short-lived signed URLs against this base + <c>/forge/artifacts/{name}</c> at provision
    /// time (via <see cref="IArtifactUrlSigner"/>). Blank until set for the first live run.
    /// </summary>
    public string PortalPublicBaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// The base-bundle artifact name the box fetches (resolved to <c>base-bundle/&lt;id&gt;.tar.gz</c> under the
    /// artifacts directory). Defaults to <c>base-bundle/all</c>; override per deployment once a bundle is staged.
    /// </summary>
    public string BaseBundleName { get; set; } = "base-bundle/all";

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

/// <summary>
/// The per-region launch defaults: the Hyperstack environment and pre-registered SSH keypair a box in this
/// region boots with, and optionally a region-specific OS image (else the global <see cref="HyperstackOptions.ImageName"/>).
/// </summary>
public sealed class HyperstackRegionDefault
{
    /// <summary>The region's Hyperstack environment (the API's <c>environment_name</c>), e.g. <c>default-NORWAY-1</c>.</summary>
    public string EnvironmentName { get; set; } = string.Empty;

    /// <summary>The region's pre-registered SSH key (the API's <c>key_name</c>), e.g. <c>Norway</c> / <c>canada</c>.</summary>
    public string KeyName { get; set; } = string.Empty;

    /// <summary>Optional region-specific OS image; blank ⇒ use the global <see cref="HyperstackOptions.ImageName"/>.</summary>
    public string ImageName { get; set; } = string.Empty;
}

/// <summary>
/// Locked-down break-glass SSH for a provisioned box. OFF by default; even when on it does the MINIMUM:
/// it forces a floating IP and adds ONE port-22 ingress rule scoped to a single source CIDR. There is no
/// path here that opens SSH to the world by default — <see cref="AllowedCidr"/> is REQUIRED when
/// <see cref="Enabled"/> is set (a blank CIDR is treated as SSH disabled, with a warning), and the wildcard
/// <c>0.0.0.0/0</c> is refused unless <see cref="AllowAnySshSource"/> is explicitly set.
/// </summary>
public sealed class BreakGlassSshOptions
{
    /// <summary>
    /// Master switch for break-glass SSH. Default <c>false</c>. When true a valid <see cref="AllowedCidr"/>
    /// is REQUIRED; with it the provisioner forces a floating IP and posts a port-22 ingress rule scoped to
    /// that CIDR after the box is created. A blank CIDR while enabled ⇒ SSH stays disabled (logged warning).
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The SINGLE source CIDR allowed to reach port 22 (e.g. <c>203.0.113.4/32</c>). REQUIRED when
    /// <see cref="Enabled"/> — if blank, SSH is treated as disabled and a warning is logged; the provisioner
    /// NEVER falls back to <c>0.0.0.0/0</c>. The wildcard <c>0.0.0.0/0</c> is refused unless
    /// <see cref="AllowAnySshSource"/> is also set.
    /// </summary>
    public string AllowedCidr { get; set; } = string.Empty;

    /// <summary>
    /// Explicit, deliberate opt-in to allow <see cref="AllowedCidr"/> = <c>0.0.0.0/0</c> (SSH open to the
    /// whole internet). Default <c>false</c>: with the wildcard CIDR and this flag false, the rule is REFUSED
    /// (logged prominently) and never posted. Set true ONLY for a transient, knowingly-exposed break-glass box.
    /// </summary>
    public bool AllowAnySshSource { get; set; }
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

    /// <summary>
    /// The GPU model (pricebook key), e.g. <c>RTX-A4000</c> / <c>RTX-A6000</c>. BLANK for a CPU-only flavour
    /// (<c>n1-cpu-*</c>) — which switches the cost model from per-GPU to the metered vCPU/RAM/disk rates.
    /// </summary>
    public string Gpu { get; set; } = string.Empty;

    /// <summary>How many GPUs the flavour carries; for a GPU flavour box hourly cost = <c>GpuCount × pricePerGpuHour</c>.</summary>
    public int GpuCount { get; set; } = 1;

    /// <summary>vCPU the flavour carries (e.g. A4000x1=4, A6000x2=60). Sizes the provisioned RemoteServer row, and
    /// for a CPU-only flavour also drives the metered cost (<c>Cpu × vCPU-rate</c>).</summary>
    public int Cores { get; set; }

    /// <summary>RAM (GB) the flavour carries. Sizes the provisioned RemoteServer row (0 ⇒ let capacity follow the
    /// tier), and for a CPU-only flavour also drives the metered cost (<c>RamGb × RAM-rate</c>).</summary>
    public int RamGb { get; set; }

    /// <summary>Hypervisor-local disk (GB) the flavour carries. Only billed for a CPU-only flavour
    /// (<c>DiskGb × storage-rate</c>); irrelevant on a GPU flavour (vCPU/RAM/disk are free there).</summary>
    public int DiskGb { get; set; }

    /// <summary>
    /// True when this is a CPU-only flavour (no GPU model set) — priced by the metered vCPU/RAM/disk rates rather
    /// than per GPU. These flavours are ALWAYS in stock in both regions, so they form the never-fails fallback tail.
    /// </summary>
    public bool IsCpuOnly => string.IsNullOrWhiteSpace(Gpu);

    /// <summary>
    /// True when this is a SPOT (reclaimable) flavour — the provider may reclaim the box WITHOUT notice. Computed:
    /// the <see cref="FlavorName"/> ends with <c>-spot</c> OR the <see cref="Gpu"/> contains <c>spot</c>
    /// (case-insensitive). Spot is cheaper but interruption-prone, so the allocator allows it ONLY for
    /// interruption-tolerant job classes (never a Paid customer build — see <see cref="BuildJobClass"/>).
    /// </summary>
    public bool IsSpot
        => FlavorName.EndsWith("-spot", StringComparison.OrdinalIgnoreCase)
           || Gpu.Contains("spot", StringComparison.OrdinalIgnoreCase);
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

/// <summary>Job-class policy helpers.</summary>
public static class BuildJobClassExtensions
{
    /// <summary>
    /// Whether SPOT (reclaimable) boxes may serve this job class. SPOT boxes can be reclaimed by the provider
    /// WITHOUT notice, so they are allowed ONLY for interruption-tolerant work: <see cref="BuildJobClass.Testing"/>
    /// (and anything else non-paid) ⇒ true; a <see cref="BuildJobClass.Paid"/> customer build ⇒ false.
    /// </summary>
    public static bool AllowsSpot(this BuildJobClass jobClass) => jobClass != BuildJobClass.Paid;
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

/// <summary>
/// The metered hourly rates a CPU-only flavour is billed at (vCPU/RAM/disk), the second of the two cost models.
/// Locked figures: vCPU $0.05/vCPU/hr, RAM $0.025/GB/hr, hypervisor-local storage $0.000483871/GB-disk/hr.
/// Money is <c>decimal</c>. (GPU flavours bill per GPU instead; their vCPU/RAM/disk are free.)
/// </summary>
public sealed class CpuOnlyRatesPerHour
{
    /// <summary>$ per vCPU per hour (pricebook <c>vCPU (cpu-only-flavors)</c>). Default $0.05.</summary>
    public decimal VCpu { get; set; } = 0.05m;

    /// <summary>$ per GB of RAM per hour (pricebook <c>RAM (cpu-only-flavors)</c>). Default $0.025.</summary>
    public decimal RamGb { get; set; } = 0.025m;

    /// <summary>$ per GB of hypervisor-local disk per hour (pricebook <c>hypervisor-local-storage (cpu-only-flavors)</c>). Default $0.000483871.</summary>
    public decimal DiskGb { get; set; } = 0.000483871m;
}
