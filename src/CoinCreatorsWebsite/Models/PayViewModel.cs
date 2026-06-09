using CoinCreatorsWebsite.Services.Payments;

namespace CoinCreatorsWebsite.Models;

/// <summary>View model for the crypto deposit (Pay) page (Bitcoin or Litecoin).</summary>
public class PayViewModel
{
    public required CoinRequest Request { get; init; }

    /// <summary>The active deposit intent, if one is allocated.</summary>
    public PaymentIntent? Intent { get; init; }

    /// <summary>The coin this payment is settled in (from the intent, else the order, else Bitcoin).</summary>
    public PaymentCoin Coin { get; init; } = PaymentCoin.Bitcoin;

    /// <summary>False if the chosen coin is disabled / has no valid addresses configured.</summary>
    public bool Configured { get; init; }

    /// <summary>Price for this order in integer smallest-units (satoshi/litoshi, both 1e8).</summary>
    public long ExpectedSatoshis { get; init; }

    /// <summary>True once the order has cleared payment and moved to the build queue.</summary>
    public bool Paid { get; init; }

    /// <summary>The commercial order backing this payment (for the GBP headline + invoice link).</summary>
    public Order? Order { get; init; }

    // ---- Per-coin display helpers ----

    /// <summary>Display name of the coin, e.g. "Bitcoin"/"Litecoin".</summary>
    public string CoinName => CoinMeta.Name(Coin);

    /// <summary>Ticker, e.g. "BTC"/"LTC".</summary>
    public string CoinTicker => CoinMeta.Ticker(Coin);

    /// <summary>Smallest-unit name, e.g. "satoshis"/"litoshi".</summary>
    public string SmallestUnitName => CoinMeta.SmallestUnitName(Coin);

    /// <summary>Public explorer base for a tx page; append the txid.</summary>
    public string TxExplorerBase => CoinMeta.TxExplorerBase(Coin);

    /// <summary>The expected amount rendered as a whole-coin decimal string (8 dp).</summary>
    public string ExpectedCoin => CoinMeta.ToCoinString(ExpectedSatoshis);

    /// <summary>Amount seen so far rendered as a whole-coin decimal string.</summary>
    public string ReceivedCoin => CoinMeta.ToCoinString(Intent?.ReceivedSatoshis ?? 0);
}
