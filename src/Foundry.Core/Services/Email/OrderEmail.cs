using Foundry.Core.Models;
using Foundry.Core.Services.Payments;

namespace Foundry.Core.Services.Email;

/// <summary>
/// Builds the templated <see cref="EmailContent"/> for the two order documents  -  the
/// <b>receipt</b> (paid) and the <b>invoice</b> (awaiting payment)  -  from a real
/// <see cref="Order"/>, so the emailed version genuinely matches what the customer sees on the
/// site's <c>Orders/Receipt</c> and <c>Orders/Invoice</c> pages (same line items, totals, order /
/// invoice / receipt numbers, dates, and Bitcoin settlement block).
/// </summary>
public static class OrderEmail
{
    /// <summary>Receipt for a Paid order. Renders the itemised lines + total paid + settlement.</summary>
    public static EmailContent Receipt(Order order, string ownerEmail)
    {
        ArgumentNullException.ThrowIfNull(order);

        var details = new List<(string, string)>
        {
            ("Order", order.OrderNumber),
            ("Invoice", order.InvoiceNumber),
        };
        if (!string.IsNullOrEmpty(order.ReceiptNumber)) details.Add(("Receipt", order.ReceiptNumber!));
        if (order.PaidUtc is { } paid) details.Add(("Paid", paid.ToString("yyyy-MM-dd HH:mm") + " UTC"));
        if (!string.IsNullOrWhiteSpace(ownerEmail)) details.Add(("Paid by", ownerEmail));
        AddCoin(details, order);

        var isFree = order.TotalGbp <= 0m;
        var isTokens = string.Equals(order.Currency, "TOKENS", StringComparison.OrdinalIgnoreCase);

        return new EmailContent
        {
            Title = $"Receipt {order.ReceiptNumber ?? order.OrderNumber}",
            Heading = "Payment received",
            Preheader = $"Receipt for order {order.OrderNumber}",
            Paragraphs = ["Thank you  -  we've received your payment. Here is your receipt."],
            Details = details,
            StatusBadge = "Paid",
            LineItems = LineItems(order),
            TotalLabel = isTokens ? "Total paid (tokens)" : "Total paid",
            TotalValue = isTokens
                ? $"{order.TokenQuantity ?? 0:N0} tokens"
                : EmailTemplate.FormatGbp(order.TotalGbp),
            Panel = SettlementPanel(order, isFree, isTokens),
            Outro = ["Thank you for your order."],
            FooterNote = "This is your order receipt. Keep it for your records.",
        };
    }

    /// <summary>Invoice for an AwaitingPayment order. Renders lines + total + the BTC amount/address due.</summary>
    public static EmailContent Invoice(Order order, string ownerEmail, string? depositAddress)
    {
        ArgumentNullException.ThrowIfNull(order);

        var details = new List<(string, string)>
        {
            ("Invoice", order.InvoiceNumber),
            ("Order", order.OrderNumber),
            ("Date", order.CreatedUtc.ToString("yyyy-MM-dd")),
            ("Status", order.Status.ToString()),
        };
        if (!string.IsNullOrWhiteSpace(ownerEmail)) details.Add(("Billed to", ownerEmail));
        AddCoin(details, order);

        EmailPanel? panel = null;
        if (order.ExpectedSatoshis > 0)
        {
            var lines = new List<EmailParagraph>
            {
                new($"Amount: {SmallestToDecimal(order)} {Ticker(order)} " +
                    $"({order.ExpectedSatoshis:N0} {SmallestUnitName(order)}) at {EmailTemplate.FormatGbp(order.BtcGbpRateUsed)} / {Ticker(order)}"),
            };
            if (!string.IsNullOrEmpty(depositAddress))
            {
                lines.Add(new EmailParagraph($"Send to: {depositAddress}"));
            }
            panel = new EmailPanel { Heading = $"Payment due in {CoinMeta.Name(order.Coin)}", Lines = lines };
        }

        return new EmailContent
        {
            Title = $"Invoice {order.InvoiceNumber}",
            Heading = "Your invoice",
            Preheader = $"Invoice {order.InvoiceNumber} for order {order.OrderNumber}",
            Paragraphs = ["Here is the invoice for your order. Payment details are below."],
            Details = details,
            LineItems = LineItems(order),
            TotalLabel = $"Total ({order.Currency})",
            TotalValue = EmailTemplate.FormatGbp(order.TotalGbp),
            Panel = panel,
            FooterNote = "This is your order invoice.",
        };
    }

    // ---- helpers ----

    private static IReadOnlyList<EmailLineItem> LineItems(Order order) =>
        order.GetLines()
            .Select(l => new EmailLineItem(l.Description, EmailTemplate.FormatGbp(l.LineGbp)))
            .ToList();

    private static EmailPanel? SettlementPanel(Order order, bool isFree, bool isTokens)
    {
        if (isTokens)
        {
            return new EmailPanel
            {
                Heading = "Settlement",
                Lines = [new EmailParagraph($"Paid with {order.TokenQuantity ?? 0:N0} build tokens.")],
            };
        }
        if (isFree)
        {
            return new EmailPanel
            {
                Heading = "Settlement",
                Lines = [new EmailParagraph("Free order  -  no Bitcoin payment was required.")],
            };
        }

        var lines = new List<EmailParagraph>
        {
            new($"{SmallestToDecimal(order)} {Ticker(order)} ({order.ExpectedSatoshis:N0} {SmallestUnitName(order)}) " +
                $"at {EmailTemplate.FormatGbp(order.BtcGbpRateUsed)} / {Ticker(order)}"),
        };
        if (!string.IsNullOrEmpty(order.TxId))
        {
            lines.Add(new EmailParagraph($"Transaction: {order.TxId}"));
        }
        return new EmailPanel { Heading = $"{CoinMeta.Name(order.Coin)} settlement", Lines = lines };
    }

    private static void AddCoin(List<(string, string)> details, Order order)
    {
        if (order.CoinRequest is { } cr)
        {
            details.Add(("Coin", $"{cr.Name} ({cr.Ticker})"));
        }
    }

    private static string Ticker(Order order) => CoinMeta.Ticker(order.Coin);
    private static string SmallestUnitName(Order order) => CoinMeta.SmallestUnitName(order.Coin);

    // Mirror OrderDocumentViewModel: smallest-units / 1e8, trimmed.
    private static string SmallestToDecimal(Order order) =>
        (order.ExpectedSatoshis / 100_000_000m).ToString("0.########");
}
