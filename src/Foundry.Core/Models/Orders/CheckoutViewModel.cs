using System.ComponentModel.DataAnnotations;

namespace Foundry.Core.Models.Orders;

/// <summary>
/// The checkout form: the customer chooses the product, (for Custom) the modification count,
/// and a maintenance plan. Re-rendered with a live GBP total + BTC equivalent.
/// </summary>
public sealed class CheckoutViewModel
{
    /// <summary>The coin spec being purchased.</summary>
    public int CoinRequestId { get; set; }

    public string CoinName { get; set; } = string.Empty;
    public string CoinTicker { get; set; } = string.Empty;

    [Display(Name = "Product")]
    public ProductCode ProductCode { get; set; } = ProductCode.Demo;

    [Display(Name = "Modifications")]
    [Range(1, 999, ErrorMessage = "Choose how many modifications (1, 2, 3, or 4+).")]
    public int ModificationCount { get; set; } = 1;

    [Display(Name = "Maintenance plan")]
    public MaintenancePlan MaintenancePlan { get; set; } = MaintenancePlan.Monthly;

    /// <summary>The cryptocurrency to settle in (only Enabled coins are offered).</summary>
    [Display(Name = "Pay with")]
    public PaymentCoin Coin { get; set; } = PaymentCoin.Bitcoin;

    /// <summary>
    /// The server-authoritative count of unsafe knob values for this spec (set from
    /// <c>CoinRequest.UnsafeValueCount</c>, never the client). Drives the GBP10-per-override pricing line
    /// on paid tiers. Round-tripped as a hidden field so the POST/preview keep the server figure.
    /// </summary>
    public int UnsafeValueCount { get; set; }

    // ---- Computed for display (filled by the controller) ----

    public IReadOnlyList<OrderLine> Lines { get; set; } = [];
    public decimal SubtotalGbp { get; set; }
    public decimal TotalGbp { get; set; }

    /// <summary>The coins offered at checkout (enabled + non-empty pool).</summary>
    public IReadOnlyList<PaymentCoin> AvailableCoins { get; set; } = [];

    /// <summary>Live crypto equivalent of the total in the chosen coin (decimal, 8dp display).</summary>
    public decimal TotalCoin { get; set; }

    /// <summary>The live GBP/coin rate used for the crypto estimate on this page (chosen coin).</summary>
    public decimal RateGbpPerCoin { get; set; }

    /// <summary>Live BTC equivalent of the total  -  retained for the BTC-only preview path.</summary>
    public decimal TotalBtc { get; set; }

    /// <summary>The live GBP/BTC rate (BTC-only preview path).</summary>
    public decimal RateGbpPerBtc { get; set; }

    /// <summary>True when the demo-per-year limit blocks a new free demo for this user.</summary>
    public bool DemoLimitReached { get; set; }

    /// <summary>How many demos the user has already taken in the rolling year.</summary>
    public int DemosThisYear { get; set; }
}
