using Foundry.Core.Models;
using Foundry.Core.Models.Business;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>Filterable, paged list of all coin requests across all users.</summary>
public sealed class OrdersIndexViewModel
{
    public IReadOnlyList<OrderRow> Orders { get; set; } = [];

    // Active filters (echoed back into the form).
    public CoinRequestStatus? Status { get; set; }
    public CoinTier? Tier { get; set; }
    public string? Search { get; set; }

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 10;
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

    /// <summary>
    /// The structured, human-readable summary of the coin's key spec knobs, surfaced above the
    /// raw recipe JSON. Each entry is a (label, value) pair; only populated fields are added.
    /// </summary>
    public IReadOnlyList<SpecField> SpecSummary { get; set; } = [];
}

/// <summary>One labelled coin-spec value for the structured summary panel.</summary>
public sealed record SpecField(string Label, string Value);

/// <summary>
/// Admin-side printable invoice / receipt for any customer's order. Carries the order (with its
/// coin spec + payment intent), the owner's email, the business identity, and the coin's display
/// metadata so the document renders standalone (no owner-scoped lookups in the view).
/// </summary>
public sealed class OrderDocumentAdminViewModel
{
    /// <summary>True when this document is a receipt (paid order); false for an invoice.</summary>
    public bool IsReceipt { get; init; }

    public Order Order { get; init; } = null!;
    public CoinRequest? Request { get; init; }

    /// <summary>The settling/most-recent payment intent for this order, if any (rate + tx + paid info).</summary>
    public PaymentIntent? Intent { get; init; }

    public string OwnerEmail { get; init; } = "(unknown)";

    public BusinessOptions Business { get; init; } = new();

    /// <summary>The crypto coin the order was settled (or is to be settled) in.</summary>
    public PaymentCoin Coin => Order.Coin;
}
