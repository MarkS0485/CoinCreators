using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>Outcome of trying to allocate a payment intent for a paid order.</summary>
public enum AllocationOutcome
{
    /// <summary>An intent was created (or reused) and is awaiting deposit.</summary>
    Allocated,

    /// <summary>Payments are disabled or no valid (non-placeholder) addresses are configured.</summary>
    NotConfigured,

    /// <summary>Every pool address is currently locked by an active order; retry shortly.</summary>
    NoAddressAvailable,
}

/// <summary>The result of an allocation attempt.</summary>
public record AllocationResult(AllocationOutcome Outcome, PaymentIntent? Intent);

/// <summary>
/// Allocation + locking logic for the receive-only BTC pool. An address is LOCKED to one
/// order while that order has an active (AwaitingDeposit &amp; not-expired) intent. When an
/// intent becomes Paid/Expired/Cancelled, its address returns to the pool.
/// </summary>
public sealed class PaymentService(
    AppDbContext db,
    IOptions<PaymentsOptions> options,
    ILogger<PaymentService> logger)
{
    private readonly PaymentsOptions _opts = options.Value;

    /// <summary>True if payments are enabled and at least one plausible address is configured.</summary>
    public bool IsConfigured => _opts.Enabled && BtcAddress.ValidPool(_opts.Addresses).Count > 0;

    public long PriceSatoshis => _opts.PriceSatoshis;

    /// <summary>
    /// Returns the existing active intent for an order, or allocates a new one. Allocation
    /// picks any plausible pool address not currently held by an active intent.
    /// </summary>
    /// <param name="order">
    /// The order this intent settles. When supplied, the intent's expected amount is the order's
    /// snapshotted <see cref="Order.ExpectedSatoshis"/> (GBP total × live rate) and the intent is
    /// linked to the order. When null, the legacy flat <see cref="PaymentsOptions.PriceSatoshis"/>
    /// fallback is used.
    /// </param>
    public async Task<AllocationResult> AllocateAsync(CoinRequest request, Order? order = null, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new AllocationResult(AllocationOutcome.NotConfigured, null);
        }

        // The amount to charge: the order's snapshot if present and positive, else the flat fallback.
        var expected = order is { ExpectedSatoshis: > 0 } ? order.ExpectedSatoshis : _opts.PriceSatoshis;

        // Reuse a still-active intent for this order rather than allocating a second address.
        var now = DateTime.UtcNow;
        var existing = await db.PaymentIntents
            .Where(i => i.CoinRequestId == request.Id && i.Status == PaymentStatus.AwaitingDeposit)
            .OrderByDescending(i => i.CreatedUtc)
            .FirstOrDefaultAsync(ct);

        if (existing is not null && existing.ExpiresUtc > now)
        {
            // Keep the existing intent in sync with the order amount/link if it drifted.
            var changed = false;
            if (order is not null && existing.OrderId != order.Id)
            {
                existing.OrderId = order.Id;
                changed = true;
            }
            if (existing.ExpectedSatoshis != expected)
            {
                existing.ExpectedSatoshis = expected;
                changed = true;
            }
            if (changed)
            {
                await db.SaveChangesAsync(ct);
            }
            return new AllocationResult(AllocationOutcome.Allocated, existing);
        }

        var address = await PickFreeAddressAsync(now, ct);
        if (address is null)
        {
            return new AllocationResult(AllocationOutcome.NoAddressAvailable, null);
        }

        var intent = new PaymentIntent
        {
            CoinRequestId = request.Id,
            OrderId = order?.Id,
            OwnerUserId = request.OwnerUserId,
            Address = address,
            ExpectedSatoshis = expected,
            ReceivedSatoshis = 0,
            Status = PaymentStatus.AwaitingDeposit,
            CreatedUtc = now,
            ExpiresUtc = now.AddMinutes(_opts.PaymentWindowMinutes),
        };

        db.PaymentIntents.Add(intent);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Allocated address {Address} to request {RequestId} (intent {IntentId})",
            address, request.Id, intent.Id);

        return new AllocationResult(AllocationOutcome.Allocated, intent);
    }

    /// <summary>
    /// Cancels the order's active intent (freeing its address) and allocates a fresh one.
    /// </summary>
    public async Task<AllocationResult> RestartAsync(CoinRequest request, Order? order = null, CancellationToken ct = default)
    {
        var actives = await db.PaymentIntents
            .Where(i => i.CoinRequestId == request.Id && i.Status == PaymentStatus.AwaitingDeposit)
            .ToListAsync(ct);

        foreach (var i in actives)
        {
            i.Status = PaymentStatus.Cancelled;
        }

        if (actives.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return await AllocateAsync(request, order, ct);
    }

    /// <summary>The active (AwaitingDeposit) intent for an order, if any.</summary>
    public Task<PaymentIntent?> GetActiveIntentAsync(int coinRequestId, CancellationToken ct = default)
        => db.PaymentIntents
            .Where(i => i.CoinRequestId == coinRequestId && i.Status == PaymentStatus.AwaitingDeposit)
            .OrderByDescending(i => i.CreatedUtc)
            .FirstOrDefaultAsync(ct);

    private async Task<string?> PickFreeAddressAsync(DateTime now, CancellationToken ct)
    {
        var pool = BtcAddress.ValidPool(_opts.Addresses);
        if (pool.Count == 0)
        {
            return null;
        }

        // Addresses held by an active, not-yet-expired intent are locked.
        var locked = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.AwaitingDeposit && i.ExpiresUtc > now)
            .Select(i => i.Address)
            .ToListAsync(ct);

        var lockedSet = new HashSet<string>(locked, StringComparer.Ordinal);
        return pool.FirstOrDefault(a => !lockedSet.Contains(a));
    }
}
