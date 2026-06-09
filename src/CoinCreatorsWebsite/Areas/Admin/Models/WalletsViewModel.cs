namespace CoinCreatorsWebsite.Areas.Admin.Models;

/// <summary>The BTC receive pool, joined to intent activity. Read-only (config-managed).</summary>
public sealed class WalletsViewModel
{
    public IReadOnlyList<WalletRow> Wallets { get; set; } = [];

    public int Total { get; set; }
    public int Valid { get; set; }
    public int Placeholder { get; set; }
    public int InUse { get; set; }
    public int Free => Math.Max(0, Valid - InUse);
    public bool Enabled { get; set; }
    public long PriceSatoshis { get; set; }
}

public sealed record WalletRow(
    string Address,
    bool IsValid,
    bool InUse,
    int? InUseOrderId,
    long LifetimeReceivedSatoshis,
    int IntentCount,
    DateTime? LastUsedUtc);
