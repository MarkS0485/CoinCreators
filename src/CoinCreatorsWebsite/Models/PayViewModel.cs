namespace CoinCreatorsWebsite.Models;

/// <summary>View model for the Bitcoin deposit (Pay) page.</summary>
public class PayViewModel
{
    public required CoinRequest Request { get; init; }

    /// <summary>The active deposit intent, if one is allocated.</summary>
    public PaymentIntent? Intent { get; init; }

    /// <summary>False if payments are disabled / no valid addresses are configured.</summary>
    public bool Configured { get; init; }

    /// <summary>Price for this order in integer satoshis.</summary>
    public long ExpectedSatoshis { get; init; }

    /// <summary>True once the order has cleared payment and moved to the build queue.</summary>
    public bool Paid { get; init; }

    /// <summary>The commercial order backing this payment (for the GBP headline + invoice link).</summary>
    public Order? Order { get; init; }

    /// <summary>The expected amount rendered as a BTC decimal string (8 dp, no float math for storage).</summary>
    public string ExpectedBtc => (ExpectedSatoshis / 100_000_000m).ToString("0.########");

    /// <summary>Amount seen so far rendered as a BTC decimal string.</summary>
    public string ReceivedBtc => ((Intent?.ReceivedSatoshis ?? 0) / 100_000_000m).ToString("0.########");
}
