using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>
/// Hosted service that watches every <see cref="PaymentStatus.AwaitingDeposit"/> intent.
/// Each cycle: expire past-window intents (freeing their address), then for the rest query
/// the rotating explorer, sum FRESH deposits meeting the confirmation policy, and credit /
/// queue the build when the expected amount is reached. Receive-only — it never spends.
/// </summary>
public sealed class PaymentMonitor(
    IServiceScopeFactory scopeFactory,
    IExplorerClientFactory explorers,
    IBuildHandoff handoff,
    IOptions<PaymentsOptions> options,
    ILogger<PaymentMonitor> logger) : BackgroundService
{
    private readonly PaymentsOptions _opts = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(15, _opts.PollIntervalSeconds));
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                await PollAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Payment monitor cycle failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task PollAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sp = scope.ServiceProvider;

        var now = DateTime.UtcNow;

        var intents = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.AwaitingDeposit)
            .ToListAsync(ct);

        foreach (var intent in intents)
        {
            // 1) Expire first — frees the address even if the explorer is down.
            if (intent.ExpiresUtc <= now)
            {
                intent.Status = PaymentStatus.Expired;
                logger.LogInformation("Intent {IntentId} expired (request {RequestId})",
                    intent.Id, intent.CoinRequestId);
                continue;
            }

            // 2) Watch the address using THIS intent's coin's explorer set. One address/explorer
            //    failure must not kill the loop.
            AddressDeposits deposits;
            try
            {
                var explorer = explorers.For(intent.Coin);
                deposits = await explorer.GetDepositsAsync(intent.Address, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not query deposits for intent {IntentId} ({Address})",
                    intent.Id, intent.Address);
                continue;
            }

            // 3) Sum only FRESH deposits meeting the confirmation policy. The freshness window
            //    guards against a recycled address crediting a previous order's payment.
            var freshSince = intent.CreatedUtc.AddSeconds(-_opts.FreshTxGraceSeconds);
            long received = 0;
            string? lastTxId = null;
            foreach (var tx in deposits.Transactions)
            {
                if (tx.SeenUtc < freshSince)
                {
                    continue;
                }
                if (tx.Confirmations < _opts.MinConfirmations)
                {
                    continue;
                }
                received += tx.ValueSatoshis;
                lastTxId = tx.TxId;
            }

            if (received != intent.ReceivedSatoshis)
            {
                intent.ReceivedSatoshis = received;
            }

            if (received >= intent.ExpectedSatoshis)
            {
                await CreditAndQueueAsync(db, sp, intent, lastTxId, now, ct);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task CreditAndQueueAsync(
        AppDbContext db, IServiceProvider sp, PaymentIntent intent, string? txId, DateTime now, CancellationToken ct)
    {
        // ---- No-CoinRequest order (white-label credit pack OR bespoke custom order): settle the
        //      order server-side, independent of any browser. The customer may pay and close the tab. ----
        if (intent.CoinRequestId is null)
        {
            await SettleNonBuildOrderAsync(db, sp, intent, txId, now, ct);
            return;
        }

        var request = await db.CoinRequests.FirstOrDefaultAsync(r => r.Id == intent.CoinRequestId, ct);
        if (request is null)
        {
            intent.Status = PaymentStatus.Cancelled;
            return;
        }

        intent.Status = PaymentStatus.Paid;
        intent.ConfirmedUtc = now;
        intent.ConfirmedTxId = txId;

        // Settle the order this intent belongs to (idempotent: only the first transition marks it
        // Paid, stamps the receipt/txid and refreshes the machine-readable flags for other systems).
        if (intent.OrderId is { } orderId)
        {
            var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order is not null && order.Status != OrderStatus.Paid)
            {
                order.Status = OrderStatus.Paid;
                order.PaidUtc = now;
                order.TxId = txId;
                order.ReceiptNumber ??= Pricing.OrderNumberService.ReceiptNumber(order);
                // Capture the ORIGINAL crypto amount paid so any later refund is denominated correctly.
                order.SetRefundFromIntent(intent);
                order.Flags = order.BuildFlags();
                logger.LogInformation(
                    "Order {OrderNumber} marked Paid via intent {IntentId} (tx {TxId})",
                    order.OrderNumber, intent.Id, txId);
            }
        }

        // Idempotency: only queue once. Anything past AwaitingPayment is already moving.
        if (request.Status is CoinRequestStatus.Submitted or CoinRequestStatus.AwaitingPayment)
        {
            request.Status = CoinRequestStatus.Queued;
            await db.SaveChangesAsync(ct);

            await handoff.QueueAsync(request, ct);
            logger.LogInformation(
                "Intent {IntentId} paid ({Received}/{Expected} sat); request {RequestId} queued (tx {TxId})",
                intent.Id, intent.ReceivedSatoshis, intent.ExpectedSatoshis, request.Id, txId);
        }
        else
        {
            // Still persist the order settlement even when the request is already moving.
            await db.SaveChangesAsync(ct);
            logger.LogInformation(
                "Intent {IntentId} paid but request {RequestId} already at {Status}; not re-queued",
                intent.Id, request.Id, request.Status);
        }
    }

    /// <summary>
    /// Settles a paid order that carries no buildable <see cref="CoinRequest"/> — a white-label
    /// CREDIT-PACK token purchase or a bespoke CUSTOM order (Wallet / Full Suite). Always runs
    /// server-side from the background monitor, so settlement never depends on the customer sitting on
    /// the Pay page. Marks the intent + order Paid, stamps the receipt + refund basis, and then:
    ///  • CREDIT-PACK: grants the order's <see cref="Order.TokenQuantity"/> tokens (idempotent via the
    ///    ledger's per-order Purchase guard);
    ///  • CUSTOM (crypto): re-anchors the support/updates window from the payment date — manual
    ///    fulfilment, so nothing is enqueued.
    /// Idempotent: a second settlement for an already-Paid order is a no-op.
    /// </summary>
    private async Task SettleNonBuildOrderAsync(
        AppDbContext db, IServiceProvider sp, PaymentIntent intent, string? txId, DateTime now, CancellationToken ct)
    {
        intent.Status = PaymentStatus.Paid;
        intent.ConfirmedUtc = now;
        intent.ConfirmedTxId = txId;

        if (intent.OrderId is not { } orderId)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        // Common Paid transition (idempotent: only the first transition stamps receipt/refund basis).
        if (order.Status != OrderStatus.Paid)
        {
            order.Status = OrderStatus.Paid;
            order.PaidUtc = now;
            order.TxId = txId;
            order.ReceiptNumber ??= Pricing.OrderNumberService.ReceiptNumber(order);
            // Capture the ORIGINAL crypto amount paid so any later refund is denominated correctly.
            order.SetRefundFromIntent(intent);
            // Custom orders: re-anchor the support / updates window from the payment date.
            if (order.IsCustom)
            {
                order.SupportUntilUtc = now.AddDays(Models.Pricing.CustomSupportDays);
            }
            order.Flags = order.BuildFlags();
            logger.LogInformation(
                "Order {OrderNumber} marked Paid via intent {IntentId} (tx {TxId})",
                order.OrderNumber, intent.Id, txId);
        }
        await db.SaveChangesAsync(ct);

        // Credit-pack only: grant the purchased tokens (idempotent).
        if (order.ProductCode == ProductCode.CreditPack
            && order.ResellerId is { } resellerId && order.TokenQuantity is { } qty)
        {
            var resellers = sp.GetRequiredService<Api.ResellerService>();
            var granted = await resellers.GrantTokensForOrderAsync(resellerId, qty, order.Id, order.OrderNumber, ct);
            logger.LogInformation(
                "Credit-pack order {OrderNumber} paid via intent {IntentId}; {Qty} tokens {Result} (tx {TxId})",
                order.OrderNumber, intent.Id, qty, granted ? "granted" : "already granted", txId);
        }
    }
}
