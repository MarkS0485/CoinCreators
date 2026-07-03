using Foundry.Core.Models;
using Foundry.Core.Services.Github;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>Aggregated figures and recent activity for the admin dashboard.</summary>
public sealed class DashboardViewModel
{
    public int TotalOrders { get; set; }
    public IReadOnlyDictionary<CoinRequestStatus, int> OrdersByStatus { get; set; }
        = new Dictionary<CoinRequestStatus, int>();
    public IReadOnlyDictionary<CoinTier, int> OrdersByTier { get; set; }
        = new Dictionary<CoinTier, int>();

    public int TotalIntents { get; set; }
    public IReadOnlyDictionary<PaymentStatus, int> IntentsByStatus { get; set; }
        = new Dictionary<PaymentStatus, int>();

    /// <summary>Sum of ReceivedSatoshis across Paid intents (lifetime revenue).</summary>
    public long RevenueSatoshis { get; set; }

    public int WalletSlotsTotal { get; set; }
    public int WalletSlotsInUse { get; set; }
    public int WalletSlotsFree => Math.Max(0, WalletSlotsTotal - WalletSlotsInUse);

    public IReadOnlyList<RecentOrderRow> RecentOrders { get; set; } = [];
    public IReadOnlyList<RecentPaymentRow> RecentPayments { get; set; } = [];

    // ---- Chart series (last 30 days, computed in the controller) ----

    /// <summary>Daily revenue points for the last 30 days (oldest -> newest), GBP + sats.</summary>
    public IReadOnlyList<RevenueDay> RevenueDays { get; set; } = [];

    /// <summary>Daily build outcomes for the last 30 days (oldest -> newest) by BuildFinishedUtc.</summary>
    public IReadOnlyList<BuildDay> BuildDays { get; set; } = [];

    /// <summary>Roll-up build counts by current status (drives the Ready/Failed/Queued figures).</summary>
    public int BuildsReady { get; set; }
    public int BuildsFailed { get; set; }
    public int BuildsQueued { get; set; }

    /// <summary>
    /// Read-only status of the operator's GitHub PAT scope check, shown when the GitHub feature is enabled.
    /// Null when GitHub:Enabled=false (the card is hidden). The token value is never carried here.
    /// </summary>
    public GitHubTokenStatus? GitHubToken { get; set; }
}

public sealed record RecentOrderRow(
    int Id, string Name, string Ticker, CoinTier Tier, CoinRequestStatus Status,
    DateTime CreatedUtc, string OwnerEmail);

public sealed record RecentPaymentRow(
    int Id, int CoinRequestId, string Ticker, string Address,
    long ExpectedSatoshis, long ReceivedSatoshis, PaymentStatus Status, DateTime CreatedUtc);

/// <summary>One day of revenue: GBP from paid Orders and satoshis from paid PaymentIntents.</summary>
/// <param name="Date">The calendar day (yyyy-MM-dd, UTC).</param>
public sealed record RevenueDay(string Date, decimal Gbp, long Satoshis);

/// <summary>One day of build outcomes by <c>BuildFinishedUtc</c>.</summary>
public sealed record BuildDay(string Date, int Ready, int Failed);
