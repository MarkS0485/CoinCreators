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

    /// <summary>
    /// The base coin: a clone of an existing chain's native spec (same algorithm/consensus) that the
    /// customer can configure. Headline £25 — this IS the price of the clone, charged once per paid build.
    /// </summary>
    public const decimal MirrorGbp = 25m;

    /// <summary>
    /// Price per "modification group" added to a base coin — each area of the spec the customer deviates
    /// from the baseline (economics, networks, rewards, difficulty, …) adds a flat £5, LINEARLY and
    /// unbounded. A base coin therefore costs <c>£25 + £5 × groups</c>. (A bespoke coin that changes the
    /// algorithm or consensus is NOT priced here — that is a Custom build from £1,000, see <see cref="CustomWalletGbp"/>.)
    /// </summary>
    public const decimal ModificationGroupGbp = 5m;

    /// <summary>The total price of a base coin with <paramref name="groups"/> modification groups: £25 + £5 × groups.</summary>
    public static decimal BaseCoinGbp(int groups) => MirrorGbp + ModificationGroupGbp * Math.Max(0, groups);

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

    /// <summary>
    /// Sample modification-group ladder for display (each group is a flat £5 added on top of the £25 base,
    /// linearly and unbounded — see <see cref="ModificationGroupGbp"/>). The <c>Gbp</c> here is the
    /// modification cost alone (£5 × groups), NOT including the £25 base. The engine prices any group count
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
    /// (new algorithm, custom consensus, bespoke engineering) — explicitly NOT a configured clone. A
    /// configured clone of an existing chain is a Base coin (from £25); a Custom build starts at £1,000.
    /// </summary>
    public const string CustomDefinition =
        "A Custom build is a proper bespoke coin — a new proof-of-work algorithm, custom consensus and " +
        "bespoke engineering, not a clone of an existing chain. (A configured clone of an existing coin is " +
        "a Base coin from £25.) Custom builds start at £1,000.";

    /// <summary>
    /// Custom Wallet: a bespoke coin (new algorithm / custom consensus, not a clone) built to spec with 90
    /// days of updates. Headline £1,000. Entitlement = <see cref="CustomWalletUpdateSessions"/> monthly
    /// update sessions over <see cref="CustomSupportDays"/> days.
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

    /// <summary>
    /// The discount applied to any JACK platform's base price when it's bought together with a coin
    /// from the foundry — 25% off. Defined once here so every "buy a coin, save 25%" price across the
    /// site is computed in exactly one place (via <see cref="WithCoinGbp"/>).
    /// </summary>
    public const decimal CoinDiscount = 0.25m;

    // The sellable JACK platforms — Platform-as-a-Service software the customer buys and runs
    // themselves. Names match TechCatalog item Names EXACTLY so the catalog and pricing can never
    // drift (asserted by AddonPricingCatalogTests). The foundation pieces — JACK.Core, JACK.RPCOnly
    // and JACK.Encryption — are not sold standalone and have no entry here. GBP values are indicative
    // and editable. Every platform carries the same two-price setup model (no-updates / with-updates),
    // and each can also be bought 25% cheaper alongside a coin (see WithCoinGbp / CoinDiscount).
    public static readonly IReadOnlyList<AddonProduct> AddonProducts = new[]
    {
        new AddonProduct("JACK.WebWallet", 150m, 250m),
        new AddonProduct("JACK.PolyMarket", 500m, 1_250m),
        new AddonProduct("JACK.Exchange", 750m, 1_750m),
        new AddonProduct("JACK.MasternodeHost", 750m, 1_750m),
        new AddonProduct("JACK.MasternodeShares", 650m, 1_500m),
    };

    public const string AddonNote =
        "Every JACK product is a platform you run yourself — wallets, masternode hosting, a shares " +
        "platform, an exchange and a prediction market — each with full auditing, KYC compliance, " +
        "logging and Slack/Discord integration built in. Each uses the same setup model: a one-off " +
        "setup price, or the setup plus our regular patch-file updates plan — “no updates” means no " +
        "feature updates, but we still patch security bugs and our CI git copilot resolves minor " +
        "issues, with update-plan systems receiving a patch-file set on a two-weekly cycle. Buy any " +
        "platform standalone at the base price, or buy a coin from the foundry and take 25% off the " +
        "platform. The white-label discount (30%) and the coin discount (25%) don't stack — the best " +
        "single discount applies. Some components — the auditors and the RPC stack inside JACK.Core — " +
        "could be separated into standalone open-source libraries; that's under consideration.";

    // ---- JACK suite pre-orders ---------------------------------------------

    /// <summary>
    /// The JACK suite is in development and sold as a PRE-ORDER. This is the expected delivery date the
    /// software ships on; orders placed now reserve a build slot and (if a coin is ordered alongside) the
    /// coin ships together as a single package. Single source of truth for the date across the site.
    /// </summary>
    public static readonly DateOnly JackExpectedDelivery = new(2026, 10, 1);

    /// <summary>Human-readable expected delivery for display, e.g. "1 October 2026".</summary>
    public static string JackExpectedDeliveryLabel =>
        JackExpectedDelivery.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Non-refundable deposit taken at checkout on a JACK pre-order — 10% of the order value. The
    /// remaining balance (<see cref="BalanceGbp"/>) is due on delivery. The deposit is non-refundable;
    /// only the balance is refundable if an order is cancelled before delivery.
    /// </summary>
    public const decimal JackPreOrderDepositPercent = 0.10m;

    /// <summary>
    /// The saving when every JACK platform is bought together as the full Suite bundle (15% off the sum of
    /// the individual platform prices). Defined once so the bundle figure is computed in exactly one place.
    /// </summary>
    public const decimal JackSuiteBundleDiscount = 0.15m;

    /// <summary>Sum of every JACK platform's standalone no-updates / with-updates price.</summary>
    public static decimal JackSuitePartsNoUpdatesGbp => AddonProducts.Sum(p => p.NoUpdatesGbp);
    public static decimal JackSuitePartsWithUpdatesGbp => AddonProducts.Sum(p => p.WithUpdatesGbp);

    /// <summary>The full-suite bundle price (all platforms) with the <see cref="JackSuiteBundleDiscount"/> applied.</summary>
    public static decimal JackSuiteNoUpdatesGbp =>
        decimal.Round(JackSuitePartsNoUpdatesGbp * (1m - JackSuiteBundleDiscount), 0, MidpointRounding.AwayFromZero);

    public static decimal JackSuiteWithUpdatesGbp =>
        decimal.Round(JackSuitePartsWithUpdatesGbp * (1m - JackSuiteBundleDiscount), 0, MidpointRounding.AwayFromZero);

    /// <summary>The non-refundable deposit (10%) for a given pre-order total, rounded to the penny.</summary>
    public static decimal DepositGbp(decimal total) =>
        decimal.Round(total * JackPreOrderDepositPercent, 2, MidpointRounding.AwayFromZero);

    /// <summary>The balance due on delivery for a given pre-order total (total minus the deposit).</summary>
    public static decimal BalanceGbp(decimal total) => total - DepositGbp(total);

    public const string JackPreOrderNote =
        "The JACK suite is in active development and available to pre-order now. A pre-order is secured with " +
        "a non-refundable 10% deposit at checkout; the remaining 90% balance is due on delivery, expected " +
        "1 October 2026. The deposit is non-refundable, but the balance is only taken on delivery. Order a " +
        "coin from the foundry at the same time and it ships together with the software as a single package.";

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

    /// <summary>
    /// Applies the <see cref="CoinDiscount"/> (25% off) to a JACK platform base price — the price when
    /// that platform is bought together with a coin from the foundry. Computed in one place so the
    /// "buy a coin, save 25%" figure can never drift, e.g. <c>WithCoinGbp(100m) == 75m</c>.
    /// </summary>
    public static decimal WithCoinGbp(decimal gbp) => gbp * (1m - CoinDiscount);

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
/// A sellable JACK platform — Platform-as-a-Service software the customer buys and runs themselves.
/// Every platform uses the same two-price setup model: <see cref="NoUpdatesGbp"/> (setup, no feature
/// updates) and <see cref="WithUpdatesGbp"/> (on the updates plan). Each price can be bought standalone
/// at the base figure, or 25% cheaper alongside a coin from the foundry — the discounted figures are
/// exposed via the <c>WithCoin*</c> members, computed through <see cref="Pricing.WithCoinGbp"/> so the
/// discount lives in exactly one place.
/// The <see cref="Name"/> must match a <c>TechCatalog</c> item Name exactly so the marketing pricing
/// view and the data-driven catalog can never drift.
/// </summary>
public sealed record AddonProduct(string Name, decimal NoUpdatesGbp, decimal WithUpdatesGbp)
{
    public string NoUpdatesDisplay => Pricing.Gbp(NoUpdatesGbp);
    public string WithUpdatesDisplay => Pricing.Gbp(WithUpdatesGbp);
    public string NoUpdatesApproxBtc => Pricing.ApproxBtc(NoUpdatesGbp);
    public string WithUpdatesApproxBtc => Pricing.ApproxBtc(WithUpdatesGbp);

    /// <summary>The "with a coin" base price (25% off <see cref="NoUpdatesGbp"/>).</summary>
    public decimal WithCoinNoUpdatesGbp => Pricing.WithCoinGbp(NoUpdatesGbp);

    /// <summary>The "with a coin" with-updates price (25% off <see cref="WithUpdatesGbp"/>).</summary>
    public decimal WithCoinWithUpdatesGbp => Pricing.WithCoinGbp(WithUpdatesGbp);

    public string WithCoinNoUpdatesDisplay => Pricing.Gbp(WithCoinNoUpdatesGbp);
    public string WithCoinWithUpdatesDisplay => Pricing.Gbp(WithCoinWithUpdatesGbp);
}
