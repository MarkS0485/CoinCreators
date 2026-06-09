using System.ComponentModel.DataAnnotations;

namespace CoinCreatorsWebsite.Models.Orders;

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

    // ---- Computed for display (filled by the controller) ----

    public IReadOnlyList<OrderLine> Lines { get; set; } = [];
    public decimal SubtotalGbp { get; set; }
    public decimal TotalGbp { get; set; }

    /// <summary>Live BTC equivalent of the total (decimal, 8dp display).</summary>
    public decimal TotalBtc { get; set; }

    /// <summary>The live GBP/BTC rate used for the BTC estimate on this page.</summary>
    public decimal RateGbpPerBtc { get; set; }

    /// <summary>True when the demo-per-year limit blocks a new free demo for this user.</summary>
    public bool DemoLimitReached { get; set; }

    /// <summary>How many demos the user has already taken in the rolling year.</summary>
    public int DemosThisYear { get; set; }
}
