namespace CoinCreatorsWebsite.Models;

/// <summary>Lifecycle of a <see cref="PaymentIntent"/> in the receive-only BTC pool.</summary>
public enum PaymentStatus
{
    /// <summary>The intent holds an address and is watching for a deposit within its window.</summary>
    AwaitingDeposit,

    /// <summary>A sufficient deposit was observed; the build has been queued.</summary>
    Paid,

    /// <summary>The payment window elapsed before a sufficient deposit was seen. Address freed.</summary>
    Expired,

    /// <summary>The customer abandoned/restarted this intent. Address freed.</summary>
    Cancelled,
}

/// <summary>
/// One Bitcoin payment attempt for a paid <see cref="CoinRequest"/>. The app is
/// receive-only: it allocates a pool address, watches it via public explorers, and
/// credits the order when enough satoshis arrive. No keys, no spends.
/// </summary>
public class PaymentIntent
{
    public int Id { get; set; }

    /// <summary>
    /// The coin spec this intent settles. NULL for a white-label CREDIT-PACK order (a token
    /// purchase has no coin request). For coin orders this is the owning <see cref="CoinRequest"/>.
    /// </summary>
    public int? CoinRequestId { get; set; }
    public CoinRequest? CoinRequest { get; set; }

    /// <summary>The order this intent settles (nullable for legacy intents created before orders).</summary>
    public int? OrderId { get; set; }
    public Order? Order { get; set; }

    /// <summary>ASP.NET Identity user id of the owner (denormalised for cheap ownership checks).</summary>
    public string OwnerUserId { get; set; } = string.Empty;

    /// <summary>
    /// Which cryptocurrency this intent is settled in. Determines the pool the address came from,
    /// the explorer set used to watch it, and how the amount is displayed. Smallest-units are 1e8
    /// for both BTC and LTC.
    /// </summary>
    public PaymentCoin Coin { get; set; } = PaymentCoin.Bitcoin;

    /// <summary>The pool address allocated to (and locked by) this intent while active.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>Amount the customer must deposit, in integer satoshis.</summary>
    public long ExpectedSatoshis { get; set; }

    /// <summary>Total fresh deposits observed so far for this intent, in integer satoshis.</summary>
    public long ReceivedSatoshis { get; set; }

    public PaymentStatus Status { get; set; } = PaymentStatus.AwaitingDeposit;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime ExpiresUtc { get; set; }

    /// <summary>Set when the intent flips to <see cref="PaymentStatus.Paid"/>.</summary>
    public DateTime? ConfirmedUtc { get; set; }

    /// <summary>The txid that pushed the running total over the expected amount.</summary>
    public string? ConfirmedTxId { get; set; }
}
