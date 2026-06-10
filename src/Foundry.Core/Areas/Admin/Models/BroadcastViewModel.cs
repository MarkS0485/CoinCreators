using Foundry.Core.Models;
using Foundry.Core.Services.Payments;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// View model for the admin <c>Broadcast</c> tool. This tool lets the operator spend BTC/LTC from
/// a private key THEY hold. Signing happens entirely client-side in the browser (bitcore-lib);
/// the private key NEVER leaves the browser and is NEVER part of this model. The server only ever
/// relays an already-signed raw transaction hex to a public broadcast API.
/// <para>
/// When opened from a refund-approved order (<see cref="OrderId"/>), the destination/amount/coin
/// are pre-filled (read-only convenience) from the order's existing refund fields so the operator
/// can settle a manual refund. None of these pre-fill fields ever carry a key.
/// </para>
/// </summary>
public sealed record BroadcastViewModel
{
    /// <summary>The coins the tool offers (single-sourced from the payment stack's supported coins).</summary>
    public IReadOnlyList<CoinOption> Coins { get; init; } = [];

    /// <summary>The coin pre-selected on load (the refund coin when pre-filled, else Bitcoin).</summary>
    public PaymentCoin SelectedCoin { get; init; } = PaymentCoin.Bitcoin;

    /// <summary>Pre-fill destination address (the customer's refund payout address), or empty.</summary>
    public string? PrefillAddress { get; init; }

    /// <summary>
    /// Pre-fill amount in whole-coin decimal string (8dp) when settling a refund, or null.
    /// Derived from the order's refund smallest-units; display/convenience only.
    /// </summary>
    public string? PrefillAmountCoin { get; init; }

    /// <summary>Pre-fill amount in integer smallest-units (sat/litoshi) when settling a refund.</summary>
    public long? PrefillAmountSmallest { get; init; }

    // ---- Refund-settlement context (present only when opened from a refund-approved order) ----

    /// <summary>The order this broadcast is settling a refund for, or null when opened standalone.</summary>
    public int? OrderId { get; init; }

    /// <summary>The human order number, for the on-page context banner.</summary>
    public string? OrderNumber { get; init; }

    /// <summary>True when this page was opened to settle an APPROVED (not yet paid) refund.</summary>
    public bool IsRefundContext => OrderId is not null;

    /// <summary>The order's refund status text (when in a refund context), for display.</summary>
    public string? RefundStatusText { get; init; }
}

/// <summary>One coin choice in the Broadcast tool, carrying everything the client JS needs.</summary>
public sealed record CoinOption(
    PaymentCoin Coin,
    string Name,
    string Ticker,
    string SmallestUnitName,
    string Hrp);
