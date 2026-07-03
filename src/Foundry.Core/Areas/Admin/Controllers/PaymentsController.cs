using System.Globalization;
using System.Text;
using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Payments;
using Foundry.Core.Services.Pricing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin")]
public class PaymentsController(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    ICryptoRateService rate,
    PaymentSettlementService settlement,
    ILogger<PaymentsController> logger) : Controller
{
    public async Task<IActionResult> Index(PaymentStatus? status)
    {
        var query = db.PaymentIntents.AsNoTracking().AsQueryable();
        if (status is { } s)
        {
            query = query.Where(i => i.Status == s);
        }

        var rows = await query
            .OrderByDescending(i => i.CreatedUtc)
            .Select(i => new PaymentRow(
                i.Id, i.CoinRequestId ?? 0,
                i.CoinRequest != null ? i.CoinRequest.Ticker : " - ",
                i.Coin,
                i.Address, i.ExpectedSatoshis, i.ReceivedSatoshis, i.Status,
                i.CreatedUtc, i.ExpiresUtc, i.ConfirmedUtc, i.ConfirmedTxId))
            .ToListAsync();

        // Live-rate chips: one per coin, looped so adding a coin needs no relayout.
        var rateChips = Enum.GetValues<PaymentCoin>()
            .Select(c => new CoinRateChip(
                CoinMeta.Ticker(c), rate.GbpPer(c), rate.IsLive(c), rate.UpdatedUtc(c)))
            .ToList();

        var vm = new PaymentsIndexViewModel
        {
            Payments = rows,
            Status = status,
            Accounting = await BuildAccountingAsync(),
            LiveRateGbpPerBtc = rate.GbpPer(PaymentCoin.Bitcoin),
            RateIsLive = rate.IsLive(PaymentCoin.Bitcoin),
            RateUpdatedUtc = rate.UpdatedUtc(PaymentCoin.Bitcoin),
            LiveRateGbpPerLtc = rate.GbpPer(PaymentCoin.Litecoin),
            LtcRateIsLive = rate.IsLive(PaymentCoin.Litecoin),
            LtcRateUpdatedUtc = rate.UpdatedUtc(PaymentCoin.Litecoin),
            RevenueDays = await BuildRevenueDaysAsync(),
            RateChips = rateChips,
        };

        return View(vm);
    }

    public async Task<IActionResult> Details(int id)
    {
        var intent = await db.PaymentIntents
            .AsNoTracking()
            .Include(i => i.CoinRequest)
            .FirstOrDefaultAsync(i => i.Id == id);

        if (intent is null)
        {
            return NotFound();
        }

        var ownerEmail = string.IsNullOrEmpty(intent.OwnerUserId)
            ? "(unknown)"
            : (await userManager.FindByIdAsync(intent.OwnerUserId))?.Email ?? "(unknown)";

        var vm = new PaymentDetailsViewModel
        {
            Intent = intent,
            Request = intent.CoinRequest,
            OwnerEmail = ownerEmail,
        };

        return View(vm);
    }

    /// <summary>
    /// Manually approve an awaiting-deposit intent as if the expected amount had been received on
    /// chain. Credits the full expected amount, marks the intent Paid, and drives the same
    /// <see cref="PaymentSettlementService"/> path the on-chain monitor uses  -  settling the order and
    /// queueing the build. This is the mechanism that moves payments forward while the monitor is inert
    /// in Development; it is also a legitimate operator tool for out-of-band settlements.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, CancellationToken ct)
    {
        var intent = await db.PaymentIntents.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (intent is null)
        {
            return NotFound();
        }

        if (intent.Status != PaymentStatus.AwaitingDeposit)
        {
            TempData["Error"] = $"Intent #{id} is {intent.Status}; only awaiting-deposit intents can be approved.";
            return RedirectToAction(nameof(Details), new { id });
        }

        // Credit the full expected amount so the accounting ledger reflects a complete receipt.
        intent.ReceivedSatoshis = intent.ExpectedSatoshis;
        await settlement.SettleAsync(intent, txId: "MANUAL-APPROVAL", now: DateTime.UtcNow, ct);

        logger.LogWarning("Admin {Admin} manually approved payment intent {IntentId}", User.Identity?.Name, id);
        TempData["Message"] = $"Payment intent #{id} manually approved.";
        return RedirectToAction(nameof(Details), new { id });
    }

    public async Task<IActionResult> ExportCsv()
    {
        var rows = await db.PaymentIntents
            .AsNoTracking()
            .OrderByDescending(i => i.CreatedUtc)
            .Select(i => new
            {
                i.Id,
                i.CreatedUtc,
                i.CoinRequestId,
                Ticker = i.CoinRequest != null ? i.CoinRequest.Ticker : "",
                i.Coin,
                i.Address,
                i.ExpectedSatoshis,
                i.ReceivedSatoshis,
                i.Status,
                i.ConfirmedUtc,
                i.ConfirmedTxId,
                OrderNumber = i.Order != null ? i.Order.OrderNumber : "",
                OrderTotalGbp = i.Order != null ? (decimal?)i.Order.TotalGbp : null,
                RateUsed = i.Order != null ? (decimal?)i.Order.BtcGbpRateUsed : null,
            })
            .ToListAsync();

        var sb = new StringBuilder();
        sb.AppendLine("id,createdUtc,coinRequest,ticker,coin,orderNumber,totalGbp,rateGbpPerCoin,address,expectedUnits,receivedUnits,status,confirmedUtc,txid");

        foreach (var r in rows)
        {
            sb.Append(r.Id).Append(',')
              .Append(Csv(r.CreatedUtc.ToString("o", CultureInfo.InvariantCulture))).Append(',')
              .Append(r.CoinRequestId).Append(',')
              .Append(Csv(r.Ticker)).Append(',')
              .Append(Csv(r.Coin.ToString())).Append(',')
              .Append(Csv(r.OrderNumber)).Append(',')
              .Append(Csv(r.OrderTotalGbp?.ToString("0.00", CultureInfo.InvariantCulture) ?? "")).Append(',')
              .Append(Csv(r.RateUsed?.ToString("0.00", CultureInfo.InvariantCulture) ?? "")).Append(',')
              .Append(Csv(r.Address)).Append(',')
              .Append(r.ExpectedSatoshis).Append(',')
              .Append(r.ReceivedSatoshis).Append(',')
              .Append(Csv(r.Status.ToString())).Append(',')
              .Append(Csv(r.ConfirmedUtc?.ToString("o", CultureInfo.InvariantCulture) ?? "")).Append(',')
              .Append(Csv(r.ConfirmedTxId ?? ""))
              .AppendLine();
        }

        var fileName = $"payment-intents-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        return File(bytes, "text/csv", fileName);
    }

    /// <summary>
    /// Daily revenue for the last 30 days (oldest -> newest): GBP from paid orders (by PaidUtc) and
    /// satoshis from paid intents (by ConfirmedUtc). Grouped in the DB, then gap-filled in memory so
    /// the chart always shows a continuous 30-day axis even on days with no receipts.
    /// </summary>
    private async Task<List<PaymentRevenueDay>> BuildRevenueDaysAsync()
    {
        var today = DateTime.UtcNow.Date;
        var windowStart = today.AddDays(-29);

        var gbpByDay = await db.Orders
            .Where(o => o.Status == OrderStatus.Paid && o.PaidUtc != null && o.PaidUtc >= windowStart)
            .GroupBy(o => o.PaidUtc!.Value.Date)
            .Select(g => new { Day = g.Key, Gbp = g.Sum(o => o.TotalGbp) })
            .ToListAsync();

        var satsByDay = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.Paid && i.ConfirmedUtc != null && i.ConfirmedUtc >= windowStart)
            .GroupBy(i => i.ConfirmedUtc!.Value.Date)
            .Select(g => new { Day = g.Key, Sats = g.Sum(x => (long?)x.ReceivedSatoshis) ?? 0L })
            .ToListAsync();

        var gbpMap = gbpByDay.ToDictionary(x => x.Day, x => x.Gbp);
        var satsMap = satsByDay.ToDictionary(x => x.Day, x => x.Sats);

        var days = new List<PaymentRevenueDay>(30);
        for (var d = windowStart; d <= today; d = d.AddDays(1))
        {
            days.Add(new PaymentRevenueDay(
                d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                gbpMap.GetValueOrDefault(d, 0m),
                satsMap.GetValueOrDefault(d, 0L)));
        }
        return days;
    }

    private async Task<AccountingSummary> BuildAccountingAsync()
    {
        var byStatus = await db.PaymentIntents
            .GroupBy(i => i.Status)
            .Select(g => new StatusTotal(
                g.Key,
                g.Count(),
                g.Sum(i => (long?)i.ReceivedSatoshis) ?? 0L))
            .ToListAsync();

        var paid = db.PaymentIntents.Where(i => i.Status == PaymentStatus.Paid);

        var totalRevenue = await paid.SumAsync(i => (long?)i.ReceivedSatoshis) ?? 0L;
        var paidCount = await paid.CountAsync();

        var now = DateTime.UtcNow;
        var startOfDay = now.Date;
        var startOfMonth = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        // Revenue is recognised when the intent confirms (ConfirmedUtc).
        var todayRevenue = await paid
            .Where(i => i.ConfirmedUtc != null && i.ConfirmedUtc >= startOfDay)
            .SumAsync(i => (long?)i.ReceivedSatoshis) ?? 0L;

        var monthRevenue = await paid
            .Where(i => i.ConfirmedUtc != null && i.ConfirmedUtc >= startOfMonth)
            .SumAsync(i => (long?)i.ReceivedSatoshis) ?? 0L;

        // GBP order ledger (commercial totals, independent of the satoshi receipts).
        var paidOrders = db.Orders.Where(o => o.Status == OrderStatus.Paid);
        var paidOrdersTotalGbp = await paidOrders.SumAsync(o => (decimal?)o.TotalGbp) ?? 0m;
        var paidOrdersCount = await paidOrders.CountAsync();
        var awaitingOrdersTotalGbp = await db.Orders
            .Where(o => o.Status == OrderStatus.AwaitingPayment)
            .SumAsync(o => (decimal?)o.TotalGbp) ?? 0m;

        return new AccountingSummary
        {
            ByStatus = byStatus,
            TotalRevenueSatoshis = totalRevenue,
            PaidCount = paidCount,
            TodayRevenueSatoshis = todayRevenue,
            MonthRevenueSatoshis = monthRevenue,
            PaidOrdersTotalGbp = paidOrdersTotalGbp,
            PaidOrdersCount = paidOrdersCount,
            AwaitingOrdersTotalGbp = awaitingOrdersTotalGbp,
        };
    }

    /// <summary>Minimal RFC-4180 CSV field escaping.</summary>
    private static string Csv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        return value;
    }
}
