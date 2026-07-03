using Foundry.Core.Models;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>The payment-intent ledger with an accounting summary.</summary>
public sealed class PaymentsIndexViewModel
{
    public IReadOnlyList<PaymentRow> Payments { get; set; } = [];
    public PaymentStatus? Status { get; set; }
    public AccountingSummary Accounting { get; set; } = new();

    /// <summary>The current live GBP/BTC rate the order pipeline is charging at.</summary>
    public decimal LiveRateGbpPerBtc { get; set; }

    /// <summary>True if a live BTC rate has been fetched (else the static GBP40,000 fallback is in use).</summary>
    public bool RateIsLive { get; set; }

    public DateTime? RateUpdatedUtc { get; set; }

    /// <summary>The current live GBP/LTC rate.</summary>
    public decimal LiveRateGbpPerLtc { get; set; }

    /// <summary>True if a live LTC rate has been fetched (else the static fallback is in use).</summary>
    public bool LtcRateIsLive { get; set; }

    public DateTime? LtcRateUpdatedUtc { get; set; }

    /// <summary>Daily revenue points for the last 30 days (oldest -> newest): GBP + sats.</summary>
    public IReadOnlyList<PaymentRevenueDay> RevenueDays { get; set; } = [];

    /// <summary>Live-rate chips for the marquee, one per coin  -  trivially extensible to N coins.</summary>
    public IReadOnlyList<CoinRateChip> RateChips { get; set; } = [];
}

/// <summary>One day of payment revenue for the finance trend chart.</summary>
public sealed record PaymentRevenueDay(string Date, decimal Gbp, long Satoshis);

/// <summary>A single coin's live-rate panel rendered as a marquee chip.</summary>
public sealed record CoinRateChip(string Ticker, decimal GbpPerCoin, bool IsLive, DateTime? UpdatedUtc);

public sealed record PaymentRow(
    int Id, int CoinRequestId, string Ticker, PaymentCoin Coin, string Address,
    long ExpectedSatoshis, long ReceivedSatoshis, PaymentStatus Status,
    DateTime CreatedUtc, DateTime ExpiresUtc, DateTime? ConfirmedUtc, string? ConfirmedTxId);

/// <summary>Aggregated bookkeeping figures for the payment ledger.</summary>
public sealed class AccountingSummary
{
    /// <summary>count + summed received satoshis, per intent status.</summary>
    public IReadOnlyList<StatusTotal> ByStatus { get; set; } = [];

    /// <summary>Lifetime revenue: summed ReceivedSatoshis across Paid intents.</summary>
    public long TotalRevenueSatoshis { get; set; }
    public int PaidCount { get; set; }

    public long TodayRevenueSatoshis { get; set; }
    public long MonthRevenueSatoshis { get; set; }

    // ---- GBP order totals (from the commercial Order ledger) ----

    /// <summary>Lifetime GBP total across Paid orders.</summary>
    public decimal PaidOrdersTotalGbp { get; set; }

    /// <summary>Count of Paid orders.</summary>
    public int PaidOrdersCount { get; set; }

    /// <summary>GBP total of orders still awaiting payment.</summary>
    public decimal AwaitingOrdersTotalGbp { get; set; }
}

public sealed record StatusTotal(PaymentStatus Status, int Count, long ReceivedSatoshis);

/// <summary>Single payment intent with its order context.</summary>
public sealed class PaymentDetailsViewModel
{
    public PaymentIntent Intent { get; set; } = null!;
    public CoinRequest? Request { get; set; }
    public string OwnerEmail { get; set; } = "(unknown)";
}
