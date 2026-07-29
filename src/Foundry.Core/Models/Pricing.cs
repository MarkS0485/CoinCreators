namespace Foundry.Core.Models;

/// <summary>
/// Single source of truth for CoinGen pricing. GBP is the headline price; an approximate
/// BTC figure is shown as a secondary cue (the <em>exact</em> BTC amount is computed at
/// checkout from the live order). The Pricing/Terms views render FROM this class so that
/// prices live in exactly one place.
/// </summary>
/// <remarks>
/// Conversion rate used across the marketing site:
/// <c>GBP1 = 0.000025 BTC = 2,500 satoshis</c>, i.e. <c>1 BTC = GBP40,000</c>.
/// </remarks>
public static class Pricing
{
    /// <summary>Satoshis per pound sterling at the marketing rate (GBP1 = 2,500 sat).</summary>
    public const long SatoshisPerGbp = 2_500;

    /// <summary>Pounds per whole bitcoin at the marketing rate (1 BTC = GBP40,000).</summary>
    public const decimal GbpPerBtc = 40_000m;

    /// <summary>Satoshis in one bitcoin.</summary>
    public const long SatoshisPerBtc = 100_000_000;

    // ---- Core wallet prices -------------------------------------------------

    /// <summary>
    /// The base coin: a clone of an existing chain's native spec (same algorithm/consensus) that the
    /// customer can configure. Headline GBP25  -  this IS the price of the clone, charged once per paid build.
    /// </summary>
    public const decimal MirrorGbp = 25m;

    /// <summary>
    /// Price per "modification group" added to a base coin  -  each area of the spec the customer deviates
    /// from the baseline (economics, networks, rewards, difficulty, ...) adds a flat GBP5, LINEARLY and
    /// unbounded. A base coin therefore costs <c>GBP25 + GBP5 x groups</c>. (A bespoke coin that changes the
    /// algorithm or consensus is NOT priced here  -  that is a Custom build from GBP1,000, see <see cref="CustomWalletGbp"/>.)
    /// </summary>
    public const decimal ModificationGroupGbp = 5m;

    /// <summary>The total price of a base coin with <paramref name="groups"/> modification groups: GBP25 + GBP5 x groups.</summary>
    public static decimal BaseCoinGbp(int groups) => MirrorGbp + ModificationGroupGbp * Math.Max(0, groups);

    /// <summary>
    /// The <c>wallet.mirror</c> product is MANDATORY on every coin build  -  paid or unpaid  -  and is
    /// never free and never waived. This is the single source of its GBP25 price (kept equal to
    /// <see cref="MirrorGbp"/> so the catalogue, pricing and checkout can never diverge). The
    /// pricing service adds a non-removable wallet.mirror line to every build quote; for a
    /// <see cref="ProductCode.Mirror"/> order the core line already carries this GBP25, so it is not
    /// added twice.
    /// </summary>
    public const decimal WalletMirrorGbp = MirrorGbp;

    /// <summary>Stable catalogue/business key for the mandatory wallet-mirror product.</summary>
    public const string WalletMirrorCode = "wallet.mirror";

    /// <summary>Invoice/receipt description for the mandatory wallet-mirror line.</summary>
    public const string WalletMirrorLineDescription = "Wallet mirror (mandatory on every build)";

    /// <summary>
    /// Per-knob surcharge for an "unsafe" value  -  a capable numeric knob set outside its policy
    /// safe range (<see cref="Recipe.PolicyCatalog"/>). GBP10 each, applied on paid tiers only; the
    /// free Demo tier previews the badge but is never charged. Stage 4 supplies the authoritative
    /// unsafe count (from the server-side PolicyValidator); the form shows a live estimate.
    /// </summary>
    public const decimal UnsafeOverrideGbp = 10m;

    /// <summary>
    /// Sample modification-group ladder for display (each group is a flat GBP5 added on top of the GBP25 base,
    /// linearly and unbounded  -  see <see cref="ModificationGroupGbp"/>). The <c>Gbp</c> here is the
    /// modification cost alone (GBP5 x groups), NOT including the GBP25 base. The engine prices any group count
    /// directly via <see cref="ModificationGroupGbp"/>, so this list is just an illustrative ladder.
    /// </summary>
    public static readonly IReadOnlyList<ModificationTier> ModificationTiers = new[]
    {
        new ModificationTier(1, 5m, "1 modification group"),
        new ModificationTier(2, 10m, "2 modification groups"),
        new ModificationTier(3, 15m, "3 modification groups"),
        new ModificationTier(4, 20m, "4 modification groups"),
    };

    // ---- Custom (bespoke, dev-fulfilled) coin SKUs --------------------------

    /// <summary>
    /// One-line definition of a Custom build, for consistent copy across the site: a PROPER bespoke coin
    /// (new algorithm, custom consensus, bespoke engineering)  -  explicitly NOT a configured clone. A
    /// configured clone of an existing chain is a Base coin (from GBP25); a Custom build starts at GBP1,000.
    /// </summary>
    public const string CustomDefinition =
        "A Custom build is a proper bespoke coin  -  a new proof-of-work algorithm, custom consensus and " +
        "bespoke engineering, not a clone of an existing chain. (A configured clone of an existing coin is " +
        "a Base coin from GBP25.) Custom builds start at GBP1,000.";

    /// <summary>
    /// Custom Wallet: a bespoke coin (new algorithm / custom consensus, not a clone) built to spec with 90
    /// days of updates. Headline GBP1,000. Entitlement = <see cref="CustomWalletUpdateSessions"/> monthly
    /// update sessions over <see cref="CustomSupportDays"/> days.
    /// </summary>
    public const decimal CustomWalletGbp = 1_000m;

    /// <summary>
    /// Custom Full Suite: a bespoke coin with 90 days of wallet updates PLUS annual software
    /// updates (web wallet / exchange / masternode / stake etc. on the chosen code packs). Headline GBP2,000.
    /// </summary>
    public const decimal CustomFullSuiteGbp = 2_000m;

    /// <summary>Update sessions bundled with a Custom Wallet (3 monthly sessions across the 90-day window).</summary>
    public const int CustomWalletUpdateSessions = 3;

    /// <summary>The support / update window for a custom build, in days (90 days = 3 monthly sessions).</summary>
    public const int CustomSupportDays = 90;

    /// <summary>
    /// Defines what a single "update session" buys, so the UI/Terms can state it precisely: 8 hours
    /// of bug-fixing, one day per month, after which the customer receives fresh code and rebuilt
    /// clients. A Custom Wallet bundles 3 monthly sessions over 90 days; the Full Suite additionally
    /// includes annual software updates for the chosen code packs.
    /// </summary>
    public const string UpdateSessionNote =
        "An \"update session\" is 8 hours of bug-fixing, one day per month  -  after which you " +
        "receive fresh code and rebuilt clients. Custom Wallet (GBP1,000) bundles 3 monthly update " +
        "sessions over 90 days; Custom Full Suite (GBP2,000) adds annual software updates for your " +
        "chosen code packs on top of the 90-day wallet sessions.";

    // ---- After-sales / maintenance -----------------------------------------

    public static readonly IReadOnlyList<MaintenanceTier> MaintenanceTiers = new[]
    {
        new MaintenanceTier("Monthly updates", 0m, "Included", "Bundled with every paid build."),
        new MaintenanceTier("Weekly updates", 100m, "/ year", "Patch sets generated weekly."),
        new MaintenanceTier("Daily updates", 400m, "/ year", "Patch sets generated daily."),
    };

    public const string MaintenanceCaveat =
        "Source-tree patching does not guarantee it will work for you, but it means you only " +
        "need to generate your own patch set from the source  -  a significant manpower saving  -  " +
        "and every checkpoint is available on GitHub.";

    // ---- Demo terms ---------------------------------------------------------

    public const int DemoExpiryDays = 90;
    public const int DemoLimitPerYear = 2;
    public const int DeliveryHours = 24;

    // ---- How source updates work -------------------------------------------

    public const string SourceUpdatesExplainer =
        "When we build your coin we commit it to our private repo, along with the genesis data. " +
        "We share that repo with you, the coin owner, and you fork it into a public repo. As a " +
        "result all our changes and updates will, in the best case, simply merge; others might " +
        "require a patch set to be generated  -  it's more or less painless. We make extensive use " +
        "of CI already, so configuring your own repo is a breeze.";

    // ---- Helpers ------------------------------------------------------------

    /// <summary>Converts a GBP amount to satoshis at the marketing rate (gbp x 2,500).</summary>
    public static long GbpToSatoshis(decimal gbp) => (long)decimal.Round(gbp * SatoshisPerGbp, MidpointRounding.AwayFromZero);

    /// <summary>Converts a GBP amount to its approximate BTC value at the marketing rate.</summary>
    public static decimal GbpToBtc(decimal gbp) => gbp / GbpPerBtc;

    /// <summary>Formats a GBP amount as a headline price string, e.g. <c>GBP25</c> or <c>GBP1,500</c>.</summary>
    public static string Gbp(decimal gbp) =>
        gbp == decimal.Truncate(gbp) ? gbp.ToString("GBP#,##0") : gbp.ToString("GBP#,##0.00");

    /// <summary>
    /// Approximate-BTC secondary label, e.g. <c>~= 0.000625 BTC</c>. Returns an empty string for GBP0.
    /// </summary>
    public static string ApproxBtc(decimal gbp)
    {
        if (gbp <= 0m) return string.Empty;
        var btc = GbpToBtc(gbp).ToString("0.########");
        return $"~= {btc} BTC";
    }
}

/// <summary>A custom-build tier priced by the number of modifications from a native spec.</summary>
public sealed record ModificationTier(int Modifications, decimal Gbp, string Label)
{
    public string GbpDisplay => Pricing.Gbp(Gbp);
    public string ApproxBtc => Pricing.ApproxBtc(Gbp);
}

/// <summary>An after-sales maintenance tier. <see cref="Gbp"/> of 0 renders as <see cref="PriceNote"/>.</summary>
public sealed record MaintenanceTier(string Name, decimal Gbp, string PriceNote, string Detail)
{
    public bool IsIncluded => Gbp <= 0m;
    public string GbpDisplay => IsIncluded ? PriceNote : Pricing.Gbp(Gbp);
    public string Suffix => IsIncluded ? string.Empty : PriceNote;
    public string ApproxBtc => Pricing.ApproxBtc(Gbp);
}
