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
