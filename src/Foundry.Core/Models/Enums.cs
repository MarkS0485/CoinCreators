namespace Foundry.Core.Models;

/// <summary>
/// Lifecycle of a <see cref="CoinRequest"/> as it moves from submission through
/// payment, the handoff to the daily build engine, and final delivery.
/// </summary>
public enum CoinRequestStatus
{
    /// <summary>The spec has been captured but not yet confirmed/paid.</summary>
    Submitted,

    /// <summary>Confirmed; waiting for payment to clear (paid tier, future use).</summary>
    AwaitingPayment,

    /// <summary>Payment cleared (or free demo); recipe written to the build intake folder.</summary>
    Queued,

    /// <summary>The daily build engine has picked the recipe up and is compiling it.</summary>
    Building,

    /// <summary>An artifact is available to download.</summary>
    Ready,

    /// <summary>The build engine reported a failure.</summary>
    Failed,

    /// <summary>A demo artifact has passed its 90-day window and self-terminated.</summary>
    Expired,
}

/// <summary>
/// The coin family the customer is generating. Maps to a default base chain / version /
/// algorithm via <see cref="Recipe.CoinTypeCatalog"/>.
/// </summary>
public enum CoinFamily
{
    /// <summary>Proof-of-work coin (Bitcoin base).</summary>
    Pow,

    /// <summary>Masternode coin (Dash base).</summary>
    Masternode,

    /// <summary>Proof-of-stake coin (PIVX base).</summary>
    Pos,

    /// <summary>Asset/token-layer coin (Ravencoin base).</summary>
    Token,
}

/// <summary>Commercial tier the customer selected for a request.</summary>
public enum CoinTier
{
    /// <summary>Free demo coin: almost-full source, self-terminates after 90 days.</summary>
    Demo,

    /// <summary>Paid coin: full coin to spec, all source included.</summary>
    Paid,
}

/// <summary>
/// The core product an <see cref="Order"/> is for. Drives the priced core-wallet line.
/// </summary>
public enum ProductCode
{
    /// <summary>Free demo coin (£0). Limited to <see cref="Pricing.DemoLimitPerYear"/> per user per rolling year.</summary>
    Demo,

    /// <summary>Faithful clone of an existing coin's native spec. Flat <see cref="Pricing.MirrorGbp"/>.</summary>
    Mirror,

    /// <summary>Custom build priced by the number of modifications (see <see cref="Pricing.ModificationTiers"/>).</summary>
    Custom,

    /// <summary>
    /// A prepaid build-token pack bought by a white-label reseller (priced from
    /// <c>WhiteLabel:TokenTiers</c>, quantity in <see cref="Order.TokenQuantity"/>). Not a coin build.
    /// </summary>
    CreditPack,

    /// <summary>
    /// Custom Wallet (£1000): a bespoke coin with 90 days of updates (3 monthly update sessions).
    /// Priced from <see cref="Pricing.CustomWalletGbp"/>. The guided request flow is a later wave.
    /// </summary>
    CustomWallet,

    /// <summary>
    /// Custom Full Suite (£2000): a bespoke coin with 90 days of wallet updates plus annual software
    /// updates. Priced from <see cref="Pricing.CustomFullSuiteGbp"/>. Request flow is a later wave.
    /// </summary>
    CustomFullSuite,

    /// <summary>
    /// A pre-order of one or more individual JACK platforms (e.g. JACK.WebWallet). Sold as a pre-order
    /// with a non-refundable 10% deposit; balance due on delivery. See <see cref="Pricing.AddonProducts"/>.
    /// </summary>
    JackPlatform,

    /// <summary>
    /// A pre-order of the bundled full JACK Suite (every platform together at the bundle price). Sold as a
    /// pre-order with a non-refundable 10% deposit; balance due on delivery. See <see cref="Pricing.JackSuiteNoUpdatesGbp"/>.
    /// </summary>
    JackSuite,
}

/// <summary>The after-sales maintenance plan attached to an <see cref="Order"/>.</summary>
public enum MaintenancePlan
{
    /// <summary>No paid maintenance line.</summary>
    None,

    /// <summary>Monthly updates — included/£0 with every paid build.</summary>
    Monthly,

    /// <summary>Weekly updates — £100/year.</summary>
    Weekly,

    /// <summary>Daily updates — £400/year.</summary>
    Daily,
}

/// <summary>
/// Cadence helpers for the <see cref="MaintenancePlan"/> the continuous-update scheduler runs on.
/// Mapping: Monthly → 1 calendar month, Weekly → 7 days, Daily → 1 day, None → never.
/// </summary>
public static class MaintenancePlanExtensions
{
    /// <summary>True when this plan schedules recurring updates (anything but <see cref="MaintenancePlan.None"/>).</summary>
    public static bool SchedulesUpdates(this MaintenancePlan plan) => plan != MaintenancePlan.None;

    /// <summary>
    /// Advance <paramref name="from"/> by exactly one cadence period for this plan — a calendar month
    /// for Monthly (so the same day-of-month/time recurs), 7 days for Weekly, 1 day for Daily. Returns
    /// <paramref name="from"/> unchanged for <see cref="MaintenancePlan.None"/>. Used to step
    /// <c>NextUpdateDueUtc</c> to the next clockwork slot (advance the slot, never "now + cadence").
    /// </summary>
    public static DateTime AddCadence(this MaintenancePlan plan, DateTime from) => plan switch
    {
        MaintenancePlan.Monthly => from.AddMonths(1),
        MaintenancePlan.Weekly => from.AddDays(7),
        MaintenancePlan.Daily => from.AddDays(1),
        _ => from,
    };

    /// <summary>A short human label for the cadence (admin display).</summary>
    public static string CadenceLabel(this MaintenancePlan plan) => plan switch
    {
        MaintenancePlan.Monthly => "monthly",
        MaintenancePlan.Weekly => "weekly",
        MaintenancePlan.Daily => "daily",
        _ => "none",
    };
}

/// <summary>
/// The cryptocurrency a customer settles a paid order in. Both use 1e8 smallest-units
/// (Bitcoin = satoshis, Litecoin = litoshi) and native-segwit (bech32) receive addresses
/// (<c>bc1…</c> / <c>ltc1…</c>). The server holds NO private keys — only public addresses.
/// </summary>
public enum PaymentCoin
{
    /// <summary>Bitcoin. Smallest unit: satoshi (1 BTC = 100,000,000 sat). Addresses: <c>bc1…</c>.</summary>
    Bitcoin,

    /// <summary>Litecoin. Smallest unit: litoshi (1 LTC = 100,000,000 litoshi). Addresses: <c>ltc1…</c>.</summary>
    Litecoin,
}

/// <summary>
/// The catalogue grouping a <see cref="Catalog.Product"/> belongs to in the published
/// product catalogue (the DB source of record seeded from <see cref="Pricing"/>).
/// </summary>
public enum ProductCategory
{
    /// <summary>Core wallet/build products: Demo, Mirror, and the per-modification custom tiers.</summary>
    Wallet,

    /// <summary>After-sales maintenance plans (Monthly/Weekly/Daily).</summary>
    Maintenance,

    /// <summary>Additional software add-ons (Web Wallet, Masternode, Exchange, Polymarket).</summary>
    Addon,
}

/// <summary>The recurrence period for a recurring <see cref="Catalog.Product"/> price.</summary>
public enum BillingPeriod
{
    /// <summary>One-off / non-recurring price.</summary>
    None,

    /// <summary>Charged per year.</summary>
    Year,
}

/// <summary>Lifecycle of an <see cref="Order"/>.</summary>
public enum OrderStatus
{
    /// <summary>Checkout in progress; lines/totals captured but not finalised.</summary>
    Draft,

    /// <summary>Finalised paid order waiting for the Bitcoin deposit to clear.</summary>
    AwaitingPayment,

    /// <summary>Settled — free £0 demo, or a cleared BTC payment.</summary>
    Paid,

    /// <summary>Abandoned/cancelled before payment.</summary>
    Cancelled,

    /// <summary>
    /// A JACK pre-order whose non-refundable 10% deposit has cleared; the 90% balance is due on
    /// delivery (see <see cref="Order.IsPreOrder"/> / <see cref="Order.BalanceGbp"/>). The order is
    /// not fully <see cref="Paid"/> until the balance settles on delivery.
    /// </summary>
    AwaitingBalance,
}

/// <summary>
/// The refund lifecycle of an <see cref="Order"/>. Refunds are MANUAL and admin-approved: the
/// server holds no keys, so it only records that a refund is owed (and how much, in the ORIGINAL
/// crypto smallest-units) and frees the order. The actual payout is performed off-site by the
/// operator, who records the resulting <see cref="Order.RefundTxId"/>.
/// </summary>
public enum RefundStatus
{
    /// <summary>No refund requested (the default for every order).</summary>
    None,

    /// <summary>A refund has been requested (e.g. via a RefundRequest ticket) and is awaiting review.</summary>
    Requested,

    /// <summary>An admin has approved the refund; the operator owes the customer the recorded amount.</summary>
    Approved,

    /// <summary>The operator has paid the refund off-site and recorded the <see cref="Order.RefundTxId"/>.</summary>
    Paid,
}

/// <summary>
/// The custom-build flavour an <see cref="Order"/> represents when <see cref="Order.IsCustom"/> is
/// true. Drives the entitlement (update sessions / support window) recorded on payment.
/// </summary>
public enum CustomFlavour
{
    /// <summary>Not a custom build (the default).</summary>
    None,

    /// <summary>Custom Wallet (£1000): 90 days of updates (3 monthly update sessions).</summary>
    WalletOnly,

    /// <summary>Custom Full Suite (£2000): 90 days wallet + annual software updates.</summary>
    FullSuite,
}
