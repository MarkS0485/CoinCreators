using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Services.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Services.Payments;

/// <summary>
/// The single settlement path for a paid <see cref="PaymentIntent"/>, shared by the on-chain
/// <see cref="PaymentMonitor"/> and the admin "approve payment" action. Given a tracked,
/// <see cref="PaymentStatus.AwaitingDeposit"/> intent that has reached its expected amount, it marks
/// the intent Paid, settles the linked <see cref="Order"/> (idempotently), and drives the rest of the
/// workflow  -  queue the build for a buildable request, or grant credit-pack tokens / re-anchor a
/// custom order's support window. Keeping this in one place means a manual approval follows the
/// exact same path a real deposit would, so the workflow stays intact under either trigger.
/// </summary>
public sealed class PaymentSettlementService(
    AppDbContext db,
    IBuildHandoff handoff,
    IServiceProvider sp,
    NotificationDispatcher notifications,
    ILogger<PaymentSettlementService> logger)
{
    /// <summary>
    /// Settle a tracked, already-funded intent. <paramref name="intent"/> must be tracked by the same
    /// <see cref="AppDbContext"/> this service was resolved with (true for both the monitor's per-cycle
    /// scope and an MVC request scope). Idempotent: a second call for an already-Paid order is a no-op.
    /// </summary>
    public async Task SettleAsync(PaymentIntent intent, string? txId, DateTime now, CancellationToken ct)
    {
        // ---- No-CoinRequest order (white-label credit pack OR bespoke custom order): settle the
        //      order server-side, independent of any browser. The customer may pay and close the tab. ----
        if (intent.CoinRequestId is null)
        {
            await SettleNonBuildOrderAsync(intent, txId, now, ct);
            return;
        }

        var request = await db.CoinRequests.FirstOrDefaultAsync(r => r.Id == intent.CoinRequestId, ct);
        if (request is null)
        {
            intent.Status = PaymentStatus.Cancelled;
            await db.SaveChangesAsync(ct);
            return;
        }

        intent.Status = PaymentStatus.Paid;
        intent.ConfirmedUtc = now;
        intent.ConfirmedTxId = txId;

        // Whether THIS call is the first to mark the order Paid  -  gates the one-shot "payment confirmed"
        // Discord notification (enqueued only after the settlement has been persisted below).
        var orderJustPaid = false;
        Order? settledOrder = null;

        // Settle the order this intent belongs to (idempotent: only the first transition marks it
        // Paid, stamps the receipt/txid and refreshes the machine-readable flags for other systems).
        if (intent.OrderId is { } orderId)
        {
            var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
            settledOrder = order;
            if (order is not null && order.Status != OrderStatus.Paid)
            {
                orderJustPaid = true;
                order.Status = OrderStatus.Paid;
                order.PaidUtc = now;
                order.TxId = txId;
                order.ReceiptNumber ??= Pricing.OrderNumberService.ReceiptNumber(order);
                // Capture the ORIGINAL crypto amount paid so any later refund is denominated correctly.
                order.SetRefundFromIntent(intent);
                // Seed the continuous-update schedule (clockwork) anchored to the paid time-of-day.
                SeedUpdateSchedule(order, request, now);
                order.Flags = order.BuildFlags();
                logger.LogInformation(
                    "Order {OrderNumber} marked Paid via intent {IntentId} (tx {TxId})",
                    order.OrderNumber, intent.Id, txId);
            }
        }

        if (orderJustPaid && settledOrder is not null)
        {
            settledOrder.CoinRequest = request; // populate the nav so the receipt shows the coin
            await SendReceiptEmailAsync(settledOrder, ct);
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

            // Best-effort, post-commit: tell the owner's Discord channel payment landed and the build is queued.
            if (orderJustPaid)
                notifications.EnqueueDiscord(request.Id, DiscordEvent.PaymentSettled,
                    $" Payment confirmed for **{request.Name}** ({request.Ticker}). Queuing your build...");
            notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildQueued,
                $" **{request.Name}** ({request.Ticker}) is queued for build.");
        }
        else
        {
            // Still persist the order settlement even when the request is already moving.
            await db.SaveChangesAsync(ct);
            logger.LogInformation(
                "Intent {IntentId} paid but request {RequestId} already at {Status}; not re-queued",
                intent.Id, request.Id, request.Status);

            if (orderJustPaid)
                notifications.EnqueueDiscord(request.Id, DiscordEvent.PaymentSettled,
                    $" Payment confirmed for **{request.Name}** ({request.Ticker}).");
        }
    }

    /// <summary>
    /// Best-effort: email the owner their receipt the moment an order settles to Paid via the
    /// background/admin settlement path (mirrors the on-site Receipt page through the shared email
    /// template). Resolved lazily from the service provider so the settlement core stays focused; a
    /// failure is logged but never disturbs settlement  -  the order is already persisted Paid.
    /// </summary>
    private async Task SendReceiptEmailAsync(Order order, CancellationToken ct)
    {
        try
        {
            var users = sp.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>();
            var to = (await users.FindByIdAsync(order.OwnerUserId))?.Email;
            if (string.IsNullOrWhiteSpace(to))
            {
                return;
            }

            var business = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Models.Business.BusinessOptions>>().Value;
            var emailSvc = sp.GetRequiredService<Email.IEmailService>();
            var content = Email.OrderEmail.Receipt(order, to);
            var rendered = Email.EmailTemplate.Render(content, business);
            await emailSvc.SendAsync(to, $"Your receipt  -  order {order.OrderNumber}", rendered.Html, rendered.Text, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Receipt email send failed for order {OrderNumber}", order.OrderNumber);
        }
    }

    /// <summary>
    /// Seed the continuous-update schedule on the first paid build of a maintenance-plan order. The
    /// schedule is CLOCKWORK: the first run is due one cadence after the paid moment, so every run
    /// thereafter lands at the same time-of-day each period (the scheduler advances by whole cadences,
    /// never "now + cadence"). Also records the upstream ref the coin was just built against
    /// (<see cref="Order.LastUpdateBaseRef"/>) so the first Update job can tell <c>updated</c> from
    /// <c>uptodate</c>. No-op when the plan is None or the schedule is already seeded (idempotent).
    /// </summary>
    private static void SeedUpdateSchedule(Order order, CoinRequest request, DateTime paidUtc)
    {
        if (!order.MaintenancePlan.SchedulesUpdates())
        {
            return;
        }
        if (order.NextUpdateDueUtc is not null)
        {
            return; // already seeded (idempotent against a re-settlement)
        }

        order.NextUpdateDueUtc = order.MaintenancePlan.AddCadence(paidUtc);
        order.LastUpdateBaseRef ??= ResolveBuiltBaseRef(request);
    }

    /// <summary>
    /// The upstream ref the request was built against: the recipe's base resolved through the
    /// <see cref="BaseCatalog"/> (pinned commit, else the base version/tag). Null when it can't be
    /// resolved  -  the engine then falls back to a plain regenerate without a prev-base comparison.
    /// </summary>
    private static string? ResolveBuiltBaseRef(CoinRequest request)
    {
        if (ResolveBaseInfo(request) is not { } info)
        {
            return null;
        }
        return !string.IsNullOrWhiteSpace(info.Commit) ? info.Commit : info.BaseVersion;
    }

    /// <summary>Resolve the request's base chain from its stored recipe JSON (the <c>coinType.base</c> field).</summary>
    private static BaseInfo? ResolveBaseInfo(CoinRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RecipeJson))
        {
            return null;
        }
        try
        {
            var form = System.Text.Json.JsonSerializer.Deserialize<Models.Recipe.CoinRecipeForm>(
                request.RecipeJson, RecipeFormJson);
            return BaseCatalog.Find(form?.CoinType.Base);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static readonly System.Text.Json.JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Settles a paid order that carries no buildable <see cref="CoinRequest"/>  -  a white-label
    /// CREDIT-PACK token purchase or a bespoke CUSTOM order (Wallet / Full Suite). Marks the intent +
    /// order Paid, stamps the receipt + refund basis, and then:
    ///  - CREDIT-PACK: grants the order's <see cref="Order.TokenQuantity"/> tokens (idempotent via the
    ///    ledger's per-order Purchase guard);
    ///  - CUSTOM (crypto): re-anchors the support/updates window from the payment date  -  manual
    ///    fulfilment, so nothing is enqueued.
    /// Idempotent: a second settlement for an already-Paid order is a no-op.
    /// </summary>
    private async Task SettleNonBuildOrderAsync(PaymentIntent intent, string? txId, DateTime now, CancellationToken ct)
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
        var justPaid = false;
        if (order.Status != OrderStatus.Paid)
        {
            justPaid = true;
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

        if (justPaid)
        {
            await SendReceiptEmailAsync(order, ct);
        }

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
