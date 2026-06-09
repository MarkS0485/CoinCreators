using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Areas.Admin.Models;

/// <summary>The per-coin receive pools, joined to intent activity. Read-only (config-managed).</summary>
public sealed class WalletsViewModel
{
    /// <summary>One block per coin (Bitcoin, Litecoin).</summary>
    public IReadOnlyList<CoinPoolViewModel> Pools { get; set; } = [];
}

/// <summary>One coin's address pool and its in-use/free rollup.</summary>
public sealed class CoinPoolViewModel
{
    public PaymentCoin Coin { get; set; }
    public string CoinName { get; set; } = string.Empty;
    public string Ticker { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string AddressesFile { get; set; } = string.Empty;

    public IReadOnlyList<WalletRow> Wallets { get; set; } = [];

    /// <summary>Number of valid addresses loaded for this coin.</summary>
    public int Total { get; set; }

    /// <summary>Addresses currently locked by an active intent.</summary>
    public int InUse { get; set; }

    public int Free => Math.Max(0, Total - InUse);
}

public sealed record WalletRow(
    string Address,
    bool IsValid,
    bool InUse,
    int? InUseOrderId,
    long LifetimeReceivedSatoshis,
    int IntentCount,
    DateTime? LastUsedUtc);
