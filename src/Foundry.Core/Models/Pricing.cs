namespace Foundry.Core.Models;

/// <summary>
/// Single source of truth for CoinGen pricing. GBP is the headline price; an approximate
/// BTC figure is shown as a secondary cue (the <em>exact</em> BTC amount is computed at
/// checkout from the live order). The Pricing/Terms views render FROM this class so that
/// prices live in exactly one place.
/// </summary>
/// <remarks>
/// Conversion rate used across the marketing site:
/// <c>£1 = 0.000025 BTC = 2,500 satoshis</c>, i.e. <c>1 BTC = £40,000</c>.
/// </remarks>
public static class Pricing
{
    /// <summary>Satoshis per pound sterling at the marketing rate (£1 = 2,500 sat).</summary>
    public const long SatoshisPerGbp = 2_500;

    /// <summary>Pounds per whole bitcoin at the marketing rate (1 BTC = £40,000).</summary>
    public const decimal GbpPerBtc = 40_000m;

    /// <summary>Satoshis in one bitcoin.</summary>
    public const long SatoshisPerBtc = 100_000_000;

    // ---- Core wallet prices -------------------------------------------------

    /// <summary>Mirror an existing coin's native spec (a faithful clone). Headline £25.</summary>
    public const decimal MirrorGbp = 25m;

    /// <summary>
    /// The <c>wallet.mirror</c> product is MANDATORY on every coin build — paid or unpaid — and is
    /// never free and never waived. This is the single source of its £25 price (kept equal to
    /// <see cref="MirrorGbp"/> so the catalogue, pricing and checkout can never diverge). The
    /// pricing service adds a non-removable wallet.mirror line to every build quote; for a
    /// <see cref="ProductCode.Mirror"/> order the core line already carries this £25, so it is not
    /// added twice.
    /// </summary>
    public const decimal WalletMirrorGbp = MirrorGbp;

    /// <summary>Stable catalogue/business key for the mandatory wallet-mirror product.</summary>
    public const string WalletMirrorCode = "wallet.mirror";

    /// <summary>Invoice/receipt description for the mandatory wallet-mirror line.</summary>
    public const string WalletMirrorLineDescription = "Wallet mirror (mandatory on every build)";

    /// <summary>
    /// Per-knob surcharge for an "unsafe" value — a capable numeric knob set outside its policy
    /// safe range (<see cref="Recipe.PolicyCatalog"/>). £10 each, applied on paid tiers only; the
    /// free Demo tier previews the badge but is never charged. Stage 4 supplies the authoritative
    /// unsafe count (from the server-side PolicyValidator); the form shows a live estimate.
    /// </summary>
    public const decimal UnsafeOverrideGbp = 10m;

    /// <summary>Per-modification custom pricing, keyed by number of modifications from a native spec.</summary>
    public static readonly IReadOnlyList<ModificationTier> ModificationTiers = new[]
    {
        new ModificationTier(1, 5m, "1 modification"),
        new ModificationTier(2, 8m, "2 modifications"),
        new ModificationTier(3, 10m, "3 modifications"),
        new ModificationTier(4, 15m, "4 or more modifications"),
    };

    // ---- Custom (bespoke, dev-fulfilled) coin SKUs --------------------------

    /// <summary>
    /// Custom Wallet: a bespoke coin built to spec with 90 days of updates. Headline £1,000.
    /// Entitlement = <see cref="CustomWalletUpdateSessions"/> monthly update sessions over
    /// <see cref="CustomSupportDays"/> days.
    /// </summary>
    public const decimal CustomWalletGbp = 1_000m;

    /// <summary>
    /// Custom Full Suite: a bespoke coin with 90 days of wallet updates PLUS annual software
    /// updates (web wallet / exchange / masternode / stake etc. on the chosen code packs). Headline £2,000.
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
        "An “update session” is 8 hours of bug-fixing, one day per month — after which you " +
        "receive fresh code and rebuilt clients. Custom Wallet (£1,000) bundles 3 monthly update " +
        "sessions over 90 days; Custom Full Suite (£2,000) adds annual software updates for your " +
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
        "need to generate your own patch set from the source — a significant manpower saving — " +
        "and every checkpoint is available on GitHub.";

    // ---- Additional software (coming SOON) ---------------------------------

    // The sellable JACK services. Names match TechCatalog item Names EXACTLY so the catalog and
    // pricing can never drift (asserted by AddonPricingCatalogTests). The infrastructure pieces —
    // JACK.Core, JACK.RPCOnly and JACK.Encryption — are not sold standalone and have no entry here.
    // GBP values are indicative and editable. Setup-model products carry a no-updates / with-updates
    // pair; per-unit products (UnitNote set) carry a single "from {price} {UnitNote}" headline.
    public static readonly IReadOnlyList<AddonProduct> AddonProducts = new[]
    {
        new AddonProduct("JACK.WebWallet", 150m, 250m),
        new AddonProduct("JACK.Exchange", 750m, 1_750m),
        new AddonProduct("JACK.PolyMarket", 500m, 1_250m),
        new AddonProduct("JACK.MasternodeHost", 4m, 0m, "per node / month"),
        new AddonProduct("JACK.MasternodeShares", 25m, 0m, "per share"),
    };

    public const string AddonNote =
        "Most services use a setup model: a one-off setup price, or the setup plus our regular " +
        "patch-file updates plan — “no updates” means no feature updates, but we still patch " +
        "security bugs and our CI git copilot resolves minor issues, with update-plan systems " +
        "receiving a patch-file set on a two-weekly cycle. Masternode hosting is priced per node " +
        "per month (up to 100 nodes per order) and masternode shares per share. Some components — " +
        "the auditors and the RPC stack inside JACK.Core — could be separated into standalone " +
        "open-source libraries; that's under consideration.";

    // ---- Demo terms ---------------------------------------------------------

    public const int DemoExpiryDays = 90;
    public const int DemoLimitPerYear = 2;
    public const int DeliveryHours = 24;

    // ---- How source updates work -------------------------------------------

    public const string SourceUpdatesExplainer =
        "When we build your coin we commit it to our private repo, along with the genesis data. " +
        "We share that repo with you, the coin owner, and you fork it into a public repo. As a " +
        "result all our changes and updates will, in the best case, simply merge; others might " +
        "require a patch set to be generated — it's more or less painless. We make extensive use " +
        "of CI already, so configuring your own repo is a breeze.";

    // ---- Helpers ------------------------------------------------------------

    /// <summary>Converts a GBP amount to satoshis at the marketing rate (gbp × 2,500).</summary>
    public static long GbpToSatoshis(decimal gbp) => (long)decimal.Round(gbp * SatoshisPerGbp, MidpointRounding.AwayFromZero);

    /// <summary>Converts a GBP amount to its approximate BTC value at the marketing rate.</summary>
    public static decimal GbpToBtc(decimal gbp) => gbp / GbpPerBtc;

    /// <summary>Formats a GBP amount as a headline price string, e.g. <c>£25</c> or <c>£1,500</c>.</summary>
    public static string Gbp(decimal gbp) =>
        gbp == decimal.Truncate(gbp) ? gbp.ToString("£#,##0") : gbp.ToString("£#,##0.00");

    /// <summary>
    /// Approximate-BTC secondary label, e.g. <c>≈ 0.000625 BTC</c>. Returns an empty string for £0.
    /// </summary>
    public static string ApproxBtc(decimal gbp)
    {
        if (gbp <= 0m) return string.Empty;
        var btc = GbpToBtc(gbp).ToString("0.########");
        return $"≈ {btc} BTC";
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

/// <summary>
/// An additional-software product. Two pricing shapes are supported:
/// <list type="bullet">
///   <item>A <em>setup model</em> (default, <see cref="UnitNote"/> empty): two price points —
///   <see cref="NoUpdatesGbp"/> (setup, no feature updates) and <see cref="WithUpdatesGbp"/>
///   (on the updates plan).</item>
///   <item>A <em>per-unit model</em> (<see cref="UnitNote"/> set, e.g. "per node / month"): a
///   single "from {price} {UnitNote}" headline, where <see cref="NoUpdatesGbp"/> carries the
///   from-price and <see cref="WithUpdatesGbp"/> is unused.</item>
/// </list>
/// The <see cref="Name"/> must match a <c>TechCatalog</c> item Name exactly so the marketing
/// pricing view and the data-driven catalog can never drift.
/// </summary>
public sealed record AddonProduct(string Name, decimal NoUpdatesGbp, decimal WithUpdatesGbp, string UnitNote = "")
{
    /// <summary>True when this product is priced per unit (per node, per share) rather than as a setup fee.</summary>
    public bool IsPerUnit => !string.IsNullOrEmpty(UnitNote);

    public string NoUpdatesDisplay => Pricing.Gbp(NoUpdatesGbp);
    public string WithUpdatesDisplay => Pricing.Gbp(WithUpdatesGbp);
    public string NoUpdatesApproxBtc => Pricing.ApproxBtc(NoUpdatesGbp);
    public string WithUpdatesApproxBtc => Pricing.ApproxBtc(WithUpdatesGbp);
}
