using CoinCreatorsWebsite.Areas.Admin.Models;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Services.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin")]
public class WalletsController(
    AppDbContext db,
    IOptions<PaymentsOptions> paymentsOptions) : Controller
{
    private readonly PaymentsOptions _payments = paymentsOptions.Value;

    public async Task<IActionResult> Index()
    {
        // The pool as configured (trimmed, distinct), preserving operator order.
        var configured = (_payments.Addresses ?? [])
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var now = DateTime.UtcNow;

        // Per-address intent rollups in a single grouped query.
        var stats = await db.PaymentIntents
            .GroupBy(i => i.Address)
            .Select(g => new
            {
                Address = g.Key,
                Lifetime = g.Sum(i => (long?)i.ReceivedSatoshis) ?? 0L,
                Count = g.Count(),
                LastUsed = (DateTime?)g.Max(i => i.CreatedUtc),
            })
            .ToDictionaryAsync(x => x.Address, x => x);

        // Active (locked) intents map address -> order, for the in-use column.
        var active = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.AwaitingDeposit && i.ExpiresUtc > now)
            .Select(i => new { i.Address, i.CoinRequestId })
            .ToListAsync();
        var activeByAddress = active
            .GroupBy(a => a.Address, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().CoinRequestId, StringComparer.Ordinal);

        var rows = new List<WalletRow>(configured.Count);
        foreach (var address in configured)
        {
            var isValid = BtcAddress.IsPlausible(address);
            var inUse = activeByAddress.TryGetValue(address, out var orderId);
            stats.TryGetValue(address, out var s);

            rows.Add(new WalletRow(
                Address: address,
                IsValid: isValid,
                InUse: inUse,
                InUseOrderId: inUse ? orderId : null,
                LifetimeReceivedSatoshis: s?.Lifetime ?? 0L,
                IntentCount: s?.Count ?? 0,
                LastUsedUtc: s?.LastUsed));
        }

        var validCount = rows.Count(r => r.IsValid);

        var vm = new WalletsViewModel
        {
            Wallets = rows,
            Total = rows.Count,
            Valid = validCount,
            Placeholder = rows.Count - validCount,
            InUse = rows.Count(r => r.InUse),
            Enabled = _payments.Enabled,
            PriceSatoshis = _payments.PriceSatoshis,
        };

        return View(vm);
    }
}
