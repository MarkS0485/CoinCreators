using System.Security.Claims;
using System.Text.Json;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Recipe;
using CoinCreatorsWebsite.Services;
using CoinCreatorsWebsite.Services.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Controllers;

[Authorize]
public class CoinsController(
    AppDbContext db,
    IPaymentProvider payments,
    PaymentService paymentService,
    IBuildHandoff handoff,
    ILogger<CoinsController> logger) : Controller
{
    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // ---- My Coins ----
    public async Task<IActionResult> Index()
    {
        var requests = await db.CoinRequests
            .Where(r => r.OwnerUserId == UserId)
            .OrderByDescending(r => r.CreatedUtc)
            .Include(r => r.Artifacts)
            .ToListAsync();

        return View(requests);
    }

    // ---- Submit a coin spec ----
    [HttpGet]
    public IActionResult Submit() => View(BuildDefaultForm());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(CoinRecipeForm form)
    {
        if (!ModelState.IsValid)
        {
            return View(form);
        }

        var request = new CoinRequest
        {
            OwnerUserId = UserId,
            CreatedUtc = DateTime.UtcNow,
            Status = CoinRequestStatus.Submitted,
            // Summary columns for the My Coins list; the full recipe lives in RecipeJson.
            Name = form.Identity.Name,
            Ticker = form.Identity.Ticker,
            PszTimestamp = form.Identity.PszTimestamp,
            Tier = form.Tier,
            Algorithm = form.CoinType.Algorithm,
            GenesisRewardSatoshis = form.GenesisRewardSatoshis,
            RecipeJson = JsonSerializer.Serialize(form, RecipeFormJson),
        };

        db.CoinRequests.Add(request);
        await db.SaveChangesAsync();

        return RedirectToAction(nameof(Confirm), new { id = request.Id });
    }

    /// <summary>A fresh form seeded with catalog defaults for the default coin family.</summary>
    private static CoinRecipeForm BuildDefaultForm()
    {
        var form = new CoinRecipeForm();
        var defaults = CoinTypeCatalog.For(form.CoinType.Family);
        form.CoinType.Base = defaults.Base;
        form.CoinType.BaseVersion = defaults.BaseVersion;
        form.CoinType.Algorithm = defaults.Algorithm;
        form.GenesisRewardSatoshis = defaults.DefaultGenesisRewardSatoshis;
        return form;
    }

    // ---- Confirm: run payment seam, queue the build ----
    [HttpGet]
    public async Task<IActionResult> Confirm(int id)
    {
        var request = await GetOwnedRequest(id);
        if (request is null)
        {
            return NotFound();
        }

        return View(request);
    }

    [HttpPost, ActionName("Confirm")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmPost(int id)
    {
        var request = await GetOwnedRequest(id);
        if (request is null)
        {
            return NotFound();
        }

        if (request.Status != CoinRequestStatus.Submitted)
        {
            // Already processed. If it's a paid order awaiting payment, send them to Pay.
            if (request.Status == CoinRequestStatus.AwaitingPayment)
            {
                return RedirectToAction(nameof(Pay), new { id });
            }
            return RedirectToAction(nameof(Index));
        }

        // Paid coins go through the Bitcoin flow; demo coins stay free and instant.
        if (request.Tier == CoinTier.Paid)
        {
            var allocation = await paymentService.AllocateAsync(request);
            switch (allocation.Outcome)
            {
                case AllocationOutcome.NotConfigured:
                    TempData["Error"] = "Bitcoin payments are not configured yet. Please try again later.";
                    return RedirectToAction(nameof(Confirm), new { id });

                case AllocationOutcome.NoAddressAvailable:
                    TempData["Error"] = "All payment slots are currently in use. Please try again in a few minutes.";
                    return RedirectToAction(nameof(Confirm), new { id });

                default:
                    request.Status = CoinRequestStatus.AwaitingPayment;
                    await db.SaveChangesAsync();
                    logger.LogInformation("Request {RequestId} awaiting BTC payment (intent {IntentId})",
                        request.Id, allocation.Intent!.Id);
                    return RedirectToAction(nameof(Pay), new { id });
            }
        }

        // ---- Free demo path (instant) ----
        var result = await payments.ChargeAsync(request);

        db.PaymentRecords.Add(new PaymentRecord
        {
            CoinRequestId = request.Id,
            Provider = result.Provider,
            Amount = result.Amount,
            Status = result.Status,
            CreatedUtc = DateTime.UtcNow,
        });

        if (!result.Success)
        {
            request.Status = CoinRequestStatus.AwaitingPayment;
            await db.SaveChangesAsync();
            TempData["Error"] = "Payment could not be completed. Please try again.";
            return RedirectToAction(nameof(Confirm), new { id });
        }

        request.Status = CoinRequestStatus.Queued;
        await db.SaveChangesAsync();

        await handoff.QueueAsync(request);
        logger.LogInformation("Request {RequestId} confirmed and queued for build", request.Id);

        TempData["Message"] = $"\"{request.Name}\" is queued. We will build it on the next daily run.";
        return RedirectToAction(nameof(Index));
    }

    // ---- Pay: show the BTC deposit page for a paid order ----
    [HttpGet]
    public async Task<IActionResult> Pay(int id)
    {
        var request = await GetOwnedRequest(id);
        if (request is null)
        {
            return NotFound();
        }

        var vm = await BuildPayViewModel(request);
        return View(vm);
    }

    // ---- Restart payment: cancel the current intent and allocate a fresh address ----
    [HttpPost, ActionName("Restart")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RestartPost(int id)
    {
        var request = await GetOwnedRequest(id);
        if (request is null)
        {
            return NotFound();
        }

        if (request.Status is CoinRequestStatus.Queued or CoinRequestStatus.Building
            or CoinRequestStatus.Ready)
        {
            // Already paid/moving — nothing to restart.
            return RedirectToAction(nameof(Index));
        }

        var allocation = await paymentService.RestartAsync(request);
        switch (allocation.Outcome)
        {
            case AllocationOutcome.NotConfigured:
                TempData["Error"] = "Bitcoin payments are not configured yet. Please try again later.";
                break;
            case AllocationOutcome.NoAddressAvailable:
                TempData["Error"] = "All payment slots are currently in use. Please try again in a few minutes.";
                break;
            default:
                request.Status = CoinRequestStatus.AwaitingPayment;
                await db.SaveChangesAsync();
                TempData["Message"] = "A fresh payment address has been issued.";
                break;
        }

        return RedirectToAction(nameof(Pay), new { id });
    }

    // ---- Lightweight JSON status for the Pay page's periodic refresh ----
    [HttpGet]
    public async Task<IActionResult> PayStatus(int id)
    {
        var request = await GetOwnedRequest(id);
        if (request is null)
        {
            return NotFound();
        }

        var intent = await paymentService.GetActiveIntentAsync(request.Id);
        return Json(new
        {
            requestStatus = request.Status.ToString(),
            paymentStatus = intent?.Status.ToString(),
            received = intent?.ReceivedSatoshis ?? 0,
            expected = intent?.ExpectedSatoshis ?? paymentService.PriceSatoshis,
            expiresUtc = intent?.ExpiresUtc,
            paid = request.Status is CoinRequestStatus.Queued or CoinRequestStatus.Building
                or CoinRequestStatus.Ready,
        });
    }

    private async Task<PayViewModel> BuildPayViewModel(CoinRequest request)
    {
        var intent = await paymentService.GetActiveIntentAsync(request.Id);
        var paid = request.Status is CoinRequestStatus.Queued or CoinRequestStatus.Building
            or CoinRequestStatus.Ready;

        return new PayViewModel
        {
            Request = request,
            Intent = intent,
            Configured = paymentService.IsConfigured,
            ExpectedSatoshis = intent?.ExpectedSatoshis ?? paymentService.PriceSatoshis,
            Paid = paid,
        };
    }

    // ---- Download a finished artifact ----
    public async Task<IActionResult> Download(int id)
    {
        var artifact = await db.BuildArtifacts
            .Include(a => a.CoinRequest)
            .FirstOrDefaultAsync(a => a.Id == id);

        if (artifact is null || artifact.CoinRequest is null || artifact.CoinRequest.OwnerUserId != UserId)
        {
            return NotFound();
        }

        if (artifact.CoinRequest.Status != CoinRequestStatus.Ready)
        {
            TempData["Message"] = "That coin is still building. Please check back shortly.";
            return RedirectToAction(nameof(Index));
        }

        if (artifact.ExpiresUtc is { } expires && expires < DateTime.UtcNow)
        {
            TempData["Error"] = "This demo download has expired (90-day window). Paid coins keep their downloads.";
            return RedirectToAction(nameof(Index));
        }

        var fullPath = handoff.ResolveOutputPath(artifact.RelativePath);
        if (!System.IO.File.Exists(fullPath))
        {
            TempData["Error"] = "That artifact is no longer available on disk.";
            return RedirectToAction(nameof(Index));
        }

        var stream = System.IO.File.OpenRead(fullPath);
        return File(stream, "application/octet-stream", artifact.FileName);
    }

    private Task<CoinRequest?> GetOwnedRequest(int id)
        => db.CoinRequests.FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == UserId);
}
