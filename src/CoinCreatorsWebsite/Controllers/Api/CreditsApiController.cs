using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.WhiteLabel;
using CoinCreatorsWebsite.Services.Payments;
using CoinCreatorsWebsite.Services.Pricing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Controllers.Api;

/// <summary>The body of <c>POST /api/v1/credits/orders</c>: how many tokens to buy + the coin.</summary>
public sealed class CreditOrderDto
{
    public int Quantity { get; set; } = 1;
    public PaymentCoin Coin { get; set; } = PaymentCoin.Bitcoin;
}

/// <summary><c>/api/v1/credits</c> — token balance + ledger, and creating a credit-pack order.</summary>
[Route("api/v1/credits")]
public sealed class CreditsApiController(
    AppDbContext db,
    IOptions<WhiteLabelOptions> wlOptions,
    PricingService pricing,
    ICryptoRateService cryptoRate,
    OrderNumberService orderNumbers,
    PaymentService paymentService) : ApiControllerBase(db)
{
    private readonly WhiteLabelOptions _wl = wlOptions.Value;

    /// <summary>Current balance + recent ledger entries.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var r = await LoadResellerAsync(ct);
        if (r is null)
        {
            return Problem(403, "reseller.not-found", "Reseller account not found.");
        }

        var ledger = await Db.CreditLedgerEntries
            .Where(l => l.ResellerId == r.Id)
            .OrderByDescending(l => l.CreatedUtc)
            .Take(100)
            .ToListAsync(ct);

        return Ok(new
        {
            balance = r.TokenBalance,
            ledger = ledger.Select(l => new
            {
                l.Id,
                kind = l.Kind.ToString(),
                l.Delta,
                l.BalanceAfter,
                l.RelatedOrderId,
                l.RelatedCoinRequestId,
                l.Notes,
                l.CreatedUtc,
            }),
        });
    }

    /// <summary>
    /// Create a credit-pack order: prices the pack from the tier table (with the reseller discount),
    /// snapshots the crypto amount, allocates a receive address, and returns the payment details +
    /// a checkout URL. Settlement is the normal crypto flow — the server holds no funds.
    /// </summary>
    [HttpPost("orders")]
    public async Task<IActionResult> CreateOrder([FromBody] CreditOrderDto? dto, CancellationToken ct)
    {
        var r = await LoadResellerAsync(ct);
        if (r is null)
        {
            return Problem(403, "reseller.not-found", "Reseller account not found.");
        }
        if (dto is null || dto.Quantity < _wl.MinTokens || dto.Quantity > _wl.MaxTokens)
        {
            return Problem(400, "credits.invalid-quantity",
                $"Quantity must be between {_wl.MinTokens} and {_wl.MaxTokens} tokens per order.");
        }

        // Quote from the volume tiers (clamped to Min..Max). Tokens are sold at the tier price; the
        // white-label discount applies to non-token products, so it is NOT applied here.
        var tokenQuote = pricing.QuoteTokenOrder(_wl, dto.Quantity);
        var quantity = tokenQuote.Quantity;
        var unit = tokenQuote.UnitPriceGbp;
        var quote = tokenQuote.Quote;

        if (!paymentService.IsCoinConfigured(dto.Coin))
        {
            return Problem(400, "payments.coin-not-configured", $"{dto.Coin} payments are not configured.");
        }

        var order = new Order
        {
            OrderNumber = await orderNumbers.NextOrderNumberAsync(ct),
            OwnerUserId = r.OwnerUserId,
            CoinRequestId = null,
            CreatedUtc = DateTime.UtcNow,
            ProductCode = ProductCode.CreditPack,
            TokenQuantity = quantity,
            ResellerId = r.Id,
            MaintenancePlan = MaintenancePlan.None,
            Coin = dto.Coin,
            Status = OrderStatus.Draft,
        };
        order.InvoiceNumber = OrderNumberService.InvoiceNumber(order);
        order.SetLines(quote.Lines);
        order.SubtotalGbp = quote.SubtotalGbp;
        order.TotalGbp = quote.TotalGbp;
        order.BtcGbpRateUsed = cryptoRate.GbpPer(order.Coin);
        order.ExpectedSatoshis = cryptoRate.ToSmallestUnit(order.Coin, order.TotalGbp);
        order.Status = OrderStatus.AwaitingPayment;
        order.Flags = order.BuildFlags();

        Db.Orders.Add(order);
        await Db.SaveChangesAsync(ct);

        var allocation = await paymentService.AllocateForOrderAsync(order, order.Coin, ct);
        if (allocation.Outcome != AllocationOutcome.Allocated || allocation.Intent is null)
        {
            return Problem(409, "payments.no-address",
                "Could not allocate a payment address right now. Please retry shortly.");
        }

        return Created($"/api/v1/credits", new
        {
            orderId = order.Id,
            orderNumber = order.OrderNumber,
            quantity,
            unitPriceGbp = unit,
            subtotalGbp = order.SubtotalGbp,
            totalGbp = order.TotalGbp,
            discountPercent = r.DiscountPercent,
            coin = order.Coin.ToString(),
            payment = new
            {
                address = allocation.Intent.Address,
                expectedSatoshis = allocation.Intent.ExpectedSatoshis,
                expiresUtc = allocation.Intent.ExpiresUtc,
                rateGbpPerCoin = order.BtcGbpRateUsed,
            },
            checkoutUrl = Url.Action("Pay", "Reseller", new { orderId = order.Id }, Request.Scheme),
        });
    }
}
