using System.Security.Claims;
using System.Text.Json;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Recipe;
using CoinCreatorsWebsite.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Controllers;

[Authorize]
public class CoinsController(
    AppDbContext db,
    IPaymentProvider payments,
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
            // Already processed — just show My Coins.
            return RedirectToAction(nameof(Index));
        }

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
