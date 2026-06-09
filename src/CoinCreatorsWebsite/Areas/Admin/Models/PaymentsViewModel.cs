using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Areas.Admin.Models;

/// <summary>The payment-intent ledger with an accounting summary.</summary>
public sealed class PaymentsIndexViewModel
{
    public IReadOnlyList<PaymentRow> Payments { get; set; } = [];
    public PaymentStatus? Status { get; set; }
    public AccountingSummary Accounting { get; set; } = new();
}

public sealed record PaymentRow(
    int Id, int CoinRequestId, string Ticker, string Address,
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
}

public sealed record StatusTotal(PaymentStatus Status, int Count, long ReceivedSatoshis);

/// <summary>Single payment intent with its order context.</summary>
public sealed class PaymentDetailsViewModel
{
    public PaymentIntent Intent { get; set; } = null!;
    public CoinRequest? Request { get; set; }
    public string OwnerEmail { get; set; } = "(unknown)";
}
