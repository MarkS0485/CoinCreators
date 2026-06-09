namespace CoinCreatorsWebsite.Models.Orders;

/// <summary>
/// Backing model for the printable invoice and receipt pages. Carries the order plus a few
/// resolved display values (owner email, active deposit address, BTC figures, business info).
/// </summary>
public sealed class OrderDocumentViewModel
{
    public required Order Order { get; init; }

    public string OwnerEmail { get; init; } = "(your account)";

    /// <summary>The deposit address to show on an unpaid invoice (if an intent is active).</summary>
    public string? DepositAddress { get; init; }

    /// <summary>BTC amount expected / paid (decimal, from snapshotted satoshis).</summary>
    public decimal Btc => Order.ExpectedSatoshis / 100_000_000m;

    public string BtcDisplay => Btc.ToString("0.########");

    /// <summary>A block-explorer URL for the settlement txid, if any.</summary>
    public string? TxExplorerUrl =>
        string.IsNullOrEmpty(Order.TxId) ? null : $"https://mempool.space/tx/{Order.TxId}";

    // ---- Business identity (placeholders — operator to finalise) ----
    public string BusinessName => "CoinCreators";
    public string BusinessTagline => "Bespoke cryptocurrency builds";
    public string BusinessEmail => "billing@coincreators.example";
    public string BusinessUrl => "https://coincreators.example";
}
