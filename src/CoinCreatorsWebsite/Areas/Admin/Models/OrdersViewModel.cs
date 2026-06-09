using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Areas.Admin.Models;

/// <summary>Filterable, paged list of all coin requests across all users.</summary>
public sealed class OrdersIndexViewModel
{
    public IReadOnlyList<OrderRow> Orders { get; set; } = [];

    // Active filters (echoed back into the form).
    public CoinRequestStatus? Status { get; set; }
    public CoinTier? Tier { get; set; }
    public string? Search { get; set; }

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
    public int TotalCount { get; set; }
    public int TotalPages => PageSize <= 0 ? 1 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

public sealed record OrderRow(
    int Id, string Name, string Ticker, CoinTier Tier, CoinRequestStatus Status,
    DateTime CreatedUtc, string OwnerEmail,
    // Commercial order context (null when no Order exists for the request yet).
    string? OrderNumber, decimal? TotalGbp, ProductCode? ProductCode, OrderStatus? OrderStatus, int? OrderId);

/// <summary>Full detail for a single order, with its owner, payment intent and artifacts.</summary>
public sealed class OrderDetailsViewModel
{
    public CoinRequest Request { get; set; } = null!;
    public string OwnerEmail { get; set; } = "(unknown)";
    public string PrettyRecipeJson { get; set; } = string.Empty;
    public PaymentIntent? LatestIntent { get; set; }
    public IReadOnlyList<BuildArtifact> Artifacts { get; set; } = [];

    /// <summary>The commercial order tied to this spec, if any.</summary>
    public Order? Order { get; set; }
}
