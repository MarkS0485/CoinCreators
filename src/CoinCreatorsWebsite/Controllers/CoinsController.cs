using System.Security.Claims;
using System.Text.Json;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Recipe;
using CoinCreatorsWebsite.Services;
using CoinCreatorsWebsite.Services.Payments;
using CoinCreatorsWebsite.Services.Recipe;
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
    RecipeAssembler recipeAssembler,
    IRecipeValidationService recipeValidation,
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

        // Run the real build engine's recipe validator over the assembled recipe so we never
        // save/queue a spec the foundry would reject. (No-op when the engine library is absent.)
        var recipeJson = recipeAssembler.BuildJson(form);
        if (!ApplyEngineValidation(recipeJson))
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

        // Re-validate against the real engine before any build handoff: re-assemble the recipe
        // from the stored form and run the foundry validator. If it no longer passes (e.g. engine
        // rules tightened since submission), block the build and send the user back to fix it.
        if (TryAssembleRecipe(request, out var confirmRecipeJson))
        {
            var confirmResult = recipeValidation.Validate(confirmRecipeJson);
            if (!confirmResult.IsValid)
            {
                logger.LogWarning("Request {RequestId} failed engine validation at confirm; {ErrorCount} error(s)",
                    request.Id, confirmResult.Errors.Count());
                TempData["Error"] = "This coin spec is no longer valid for the build engine: "
                    + string.Join("; ", confirmResult.Errors.Select(e => $"{e.Code}: {e.Message}"))
                    + ". Please submit a corrected spec.";
                return RedirectToAction(nameof(Confirm), new { id });
            }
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

    /// <summary>
    /// Runs the real engine validator over an assembled recipe and projects any Error-severity
    /// diagnostics onto <see cref="Controller.ModelState"/>. Each engine <c>Code</c> (a field path
    /// like <c>identity.name</c>) is mapped to the matching form property path so the error lands on
    /// the right input; unmappable codes become a model-level (summary) error.
    /// </summary>
    /// <returns><c>true</c> if the recipe is valid (no errors); <c>false</c> if it was rejected.</returns>
    private bool ApplyEngineValidation(string recipeJson)
    {
        var result = recipeValidation.Validate(recipeJson);
        if (result.IsValid)
        {
            return true;
        }

        foreach (var issue in result.Errors)
        {
            ModelState.AddModelError(MapCodeToFormField(issue.Code), issue.Message);
        }

        return false;
    }

    /// <summary>
    /// Maps an engine diagnostic <c>Code</c> (dotted recipe field path) to a <see cref="CoinRecipeForm"/>
    /// model-binding key so the message attaches to the right input. Recognised top-level recipe
    /// fields are remapped to their form section; everything else becomes a summary (model-level)
    /// error via <see cref="string.Empty"/>.
    /// </summary>
    private static string MapCodeToFormField(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        // Recipe root fields that live directly on the form root.
        if (code.Equals("genesisRewardSatoshis", StringComparison.OrdinalIgnoreCase))
        {
            return nameof(CoinRecipeForm.GenesisRewardSatoshis);
        }

        // Dotted paths: <section>.<field...>. The section name matches the form property (PascalCase).
        var segments = code.Split('.');
        var section = segments[0] switch
        {
            "identity" => nameof(CoinRecipeForm.Identity),
            "branding" => nameof(CoinRecipeForm.Branding),
            "economics" => nameof(CoinRecipeForm.Economics),
            "difficulty" => nameof(CoinRecipeForm.Difficulty),
            "checkpointing" => nameof(CoinRecipeForm.Checkpointing),
            "rewards" => nameof(CoinRecipeForm.Rewards),
            "networks" => nameof(CoinRecipeForm.Networks),
            // base/baseVersion/algorithm all live under the CoinType form section.
            "base" or "baseVersion" or "algorithm" => nameof(CoinRecipeForm.CoinType),
            _ => null,
        };

        if (section is null)
        {
            // Unknown / engine-only field path: surface as a summary error.
            return string.Empty;
        }

        // Re-point a known field onto its form property where the names line up, e.g.
        // identity.name -> Identity.Name. Otherwise attach to the section itself.
        if (segments.Length > 1)
        {
            var field = char.ToUpperInvariant(segments[1][0]) + segments[1][1..];
            return $"{section}.{field}";
        }

        return section;
    }

    /// <summary>
    /// Re-builds the canonical recipe JSON from a stored request's form payload so it can be
    /// re-validated at confirm time. Returns <c>false</c> if the stored form cannot be read.
    /// </summary>
    private bool TryAssembleRecipe(CoinRequest request, out string recipeJson)
    {
        recipeJson = string.Empty;
        if (string.IsNullOrWhiteSpace(request.RecipeJson))
        {
            return false;
        }

        try
        {
            var form = JsonSerializer.Deserialize<CoinRecipeForm>(request.RecipeJson, RecipeFormJson);
            if (form is null)
            {
                return false;
            }

            recipeJson = recipeAssembler.BuildJson(form);
            return true;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Could not re-assemble recipe for request {RequestId}", request.Id);
            return false;
        }
    }
}
