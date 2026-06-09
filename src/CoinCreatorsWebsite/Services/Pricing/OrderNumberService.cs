using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Services.Pricing;

/// <summary>
/// Generates the human-friendly per-year order/invoice/receipt references.
/// Format: <c>CG-{yyyy}-{0000}</c>, sequential within each calendar year.
/// </summary>
public sealed class OrderNumberService(AppDbContext db)
{
    /// <summary>
    /// Allocates the next order number for the current UTC year. Sequence = (count of orders
    /// created this year) + 1. Not strictly concurrency-safe under heavy parallel checkout, but
    /// the column is unique-indexed so a clash fails loudly rather than silently colliding.
    /// </summary>
    public async Task<string> NextOrderNumberAsync(CancellationToken ct = default)
    {
        var year = DateTime.UtcNow.Year;
        var prefix = $"CG-{year}-";

        var lastForYear = await db.Orders
            .Where(o => o.OrderNumber.StartsWith(prefix))
            .OrderByDescending(o => o.OrderNumber)
            .Select(o => o.OrderNumber)
            .FirstOrDefaultAsync(ct);

        var next = 1;
        if (!string.IsNullOrEmpty(lastForYear))
        {
            var tail = lastForYear[prefix.Length..];
            if (int.TryParse(tail, out var n))
            {
                next = n + 1;
            }
        }

        return $"{prefix}{next:0000}";
    }

    /// <summary>Invoice number derived from the order number: <c>INV-{order-tail}</c>.</summary>
    public static string InvoiceNumber(Order order) => $"INV-{Tail(order.OrderNumber)}";

    /// <summary>Receipt number derived from the order number: <c>RCP-{order-tail}</c>.</summary>
    public static string ReceiptNumber(Order order) => $"RCP-{Tail(order.OrderNumber)}";

    private static string Tail(string orderNumber)
        => orderNumber.StartsWith("CG-", StringComparison.Ordinal) ? orderNumber[3..] : orderNumber;
}
