namespace CoinCreatorsWebsite.Models;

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
}
