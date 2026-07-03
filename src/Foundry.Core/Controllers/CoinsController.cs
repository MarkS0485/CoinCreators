using System.Security.Claims;
using System.Text.Json;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Services;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Icons;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Payments;
using Foundry.Core.Services.Recipe;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Controllers;

[Authorize]
public class CoinsController(
    AppDbContext db,
    PaymentService paymentService,
    IBuildHandoff handoff,
    RecipeAssembler recipeAssembler,
    PolicyValidator policyValidator,
    IRecipeValidationService recipeValidation,
    Foundry.Core.Services.Build.Icons.CoinIconStore iconStore,
    NotificationDispatcher notifications,
    Foundry.Core.Services.Pricing.OrderNumberService orderNumbers,
    IConfiguration config,
    IWebHostEnvironment env,
    ILogger<CoinsController> logger) : Controller
{
    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    // The policy map serialises with camelCase (and enums as strings) so the browser sees
    // the same field keys the catalog defines (e.g. "economics.blockTargetSpacingSeconds").
    private static readonly JsonSerializerOptions PolicyJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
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

    // ---- Build status + log for one of MY coins (owner-gated) ----
    public async Task<IActionResult> Details(int id)
    {
        // OWNER-GATED: a customer only ever sees their own build (never trust the id alone).
        var request = await GetOwnedRequest(id);
        if (request is null)
        {
            return NotFound();
        }

        var runs = await db.BuildRuns
            .AsNoTracking()
            .Where(b => b.CoinRequestId == request.Id)
            .OrderByDescending(b => b.Attempt)
            .ThenByDescending(b => b.Id)
            .Select(b => new BuildAttemptSummary(b.Attempt, b.Outcome, b.FinishedUtc))
            .ToListAsync();

        // ALL artifacts for this build (not just the latest)  -  the Details page renders the same
        // download dropdown as My Coins. Wallets first, the source zip last; the view filters out
        // any that have passed their 90-day demo window before rendering.
        var artifacts = await db.BuildArtifacts
            .AsNoTracking()
            .Where(a => a.CoinRequestId == request.Id)
            .OrderBy(a => a.FileName.EndsWith("-src.zip"))
            .ThenBy(a => a.FileName)
            .Select(a => new BuildArtifactRow(a.Id, a.FileName, a.SizeBytes, a.ExpiresUtc))
            .ToListAsync();

        var vm = new BuildStatusViewModel(
            request.Id,
            request.Name,
            request.Ticker,
            request.Tier,
            request.Status,
            request.CreatedUtc,
            request.BuildStartedUtc,
            request.BuildFinishedUtc,
            request.BuildAttempts,
            // SANITISED for the customer  -  strips paths, host/server names, GitHub/git/gh/work-dir lines.
            BuildLogSanitizer.Sanitize(request.BuildLog),
            request.RetryAllowedFree,
            runs,
            artifacts,
            request.RepoUrl,
            request.RepoAccessGranted);

        return View(vm);
    }

    // ---- Submit a coin spec ----
    [HttpGet]
    public IActionResult Submit()
    {
        // Embed the full policy map (every base -> its BasePolicy) so the form can gate fields
        // client-side without round-trips. camelCase + string enums match the catalog's wire keys.
        ViewData["PolicyJson"] = JsonSerializer.Serialize(BuildPolicyMap(), PolicyJson);
        // Per-base metadata for the wizard's step-1 live base panel (name/version/algorithm/family/
        // hook/status). Read by submit-wizard.js to render the selected base's settings on the right.
        ViewData["BaseMetaJson"] = JsonSerializer.Serialize(BuildBaseMeta(), PolicyJson);
        return View(BuildDefaultForm());
    }

    /// <summary>
    /// JSON for a single base's policy (capability/compatibility/safe-bounds). Handy for robustness
    /// or later progressive enhancement; the Submit page itself embeds the whole map. Falls back to
    /// the PoW/Bitcoin baseline for an unknown base (mirrors <see cref="PolicyCatalog.GetPolicy"/>).
    /// </summary>
    [HttpGet]
    public IActionResult Policy(string @base)
        => Json(PolicyCatalog.GetPolicy(@base ?? string.Empty), PolicyJson);

    /// <summary>
    /// Per-base display metadata for the wizard's step-1 live base panel: pinned version, primary
    /// algorithm, family, marketing hook and availability. Keyed by base name (case-insensitive on
    /// the client). Available bases only  -  those are the orderable ones the picker offers.
    /// </summary>
    private static object BuildBaseMeta()
        => BaseCatalog.All
            .Where(b => b.IsAvailable)
            .Select(b => new
            {
                name = b.Name,
                family = b.Family.ToString(),
                baseVersion = b.BaseVersion,
                algorithm = b.Algorithm,
                hook = b.UniqueHook,
                status = b.Status.ToString(),
            })
            .ToArray();

    /// <summary>Every base name -> its <see cref="BasePolicy"/>, for the embedded #policy-data blob.</summary>
    private static Dictionary<string, BasePolicy> BuildPolicyMap()
    {
        var map = new Dictionary<string, BasePolicy>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in BaseCatalog.All)
        {
            map[b.Name] = PolicyCatalog.GetPolicy(b.Name);
        }
        return map;
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("public")]
    public async Task<IActionResult> Submit(CoinRecipeForm form, IconUploadModel icons)
    {
        if (!ModelState.IsValid)
        {
            LogModelStateErrors("ModelState");
            return View(form);
        }

        // The submitted base must be a build-proven (Available) base for the chosen family. This
        // rejects coming-soon / unknown bases and tampering before the recipe is assembled. When a
        // valid base IS posted, it flows through unchanged; an empty/legacy post keeps the default.
        if (!string.IsNullOrWhiteSpace(form.CoinType.Base)
            && !BaseCatalog.IsAvailableFor(form.CoinType.Base, form.CoinType.Family))
        {
            ModelState.AddModelError(
                $"{nameof(CoinRecipeForm.CoinType)}.{nameof(CoinTypeSection.Base)}",
                "That base chain isn't available for the selected coin family yet. Please pick one of the available bases.");
            return View(form);
        }

        // AUTHORITATIVE policy gate (the Stage-2/3 client gating is progressive enhancement only and is
        // never trusted). Rejects values forced onto non-capable/planned knobs, forbidden feature combos
        // and bad reward splits, and recomputes the unsafe-value count server-side. Run this BEFORE the
        // recipe is assembled so a tampered post never reaches the engine.
        var policy = policyValidator.Validate(form);
        if (!policy.IsValid)
        {
            foreach (var error in policy.Errors)
            {
                // PolicyError.FieldKey is already a CoinRecipeForm model-binding key (or empty for a
                // summary error), so it binds to the right input exactly like an engine diagnostic.
                ModelState.AddModelError(error.FieldKey, error.Message);
            }
            logger.LogWarning("Coin submit '{Name}' rejected by policy: {Errors}",
                form.Identity?.Name, string.Join(" | ", policy.Errors.Select(e => $"{e.FieldKey}: {e.Message}")));
            return View(form);
        }

        // Run the real build engine's recipe validator over the assembled recipe so we never
        // save/queue a spec the foundry would reject. (No-op when the engine library is absent.)
        var recipeJson = recipeAssembler.BuildJson(form);
        if (!ApplyEngineValidation(recipeJson))
        {
            LogModelStateErrors("EngineValidation");
            return View(form);
        }

        // Optional custom wallet icons  -  PAID tier only (free/demo and custom-enquiry never reach here
        // with icons). Validate every supplied PNG up front so a bad image is rejected before we save.
        Dictionary<int, byte[]>? validatedIcons = null;
        if (form.Tier == CoinTier.Paid && icons.Any)
        {
            validatedIcons = await ValidateIconsAsync(icons);
            if (validatedIcons is null)
            {
                LogModelStateErrors("IconUpload");
                return View(form); // ModelState carries the per-file errors
            }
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
            // Authoritative server-side policy outcome, carried forward to checkout pricing.
            UnsafeValueCount = policy.UnsafeValueCount,
            UnsafeDisclaimerAccepted = policy.UnsafeValueCount > 0,
        };

        db.CoinRequests.Add(request);
        await db.SaveChangesAsync();

        // Persist the validated wallet icons now that the request id exists, and flag the build so the
        // IconInjector brands the generated source tree at build time.
        if (validatedIcons is { Count: > 0 })
        {
            foreach (var (size, bytes) in validatedIcons)
            {
                await iconStore.SaveAsync(request.Id, size, bytes);
            }
            request.HasCustomIcons = true;
            await db.SaveChangesAsync();
        }

        // Best-effort: open/seed the owner's per-coin Discord channel (only fires once they've linked Discord).
        notifications.EnqueueDiscord(request.Id, DiscordEvent.CoinCreated,
            $" New coin spec received: **{request.Name}** ({request.Ticker}). This channel will carry every update for it.");

        // TEST(e2e): with Testing:AutoCompleteOnSubmit, finalise a free Paid demo order and queue the
        // build immediately  -  skipping checkout + payment validation  -  so a self-contained local run
        // can drive the full submit->generate->build pipeline with one POST per coin and no configured
        // payment pools. This bypasses pricing + payment entirely, so it is DEFENSIVELY GATED: it is
        // a hard no-op in the Production environment regardless of config, and only fires when the
        // flag is explicitly true in a non-Production environment.
        if (IsAutoCompleteForTestEnabled())
        {
            return await AutoCompleteForTestAsync(request);
        }

        // The spec is saved; pricing/product selection happens at checkout (the order pipeline).
        return RedirectToAction("Checkout", "Orders", new { coinRequestId = request.Id });
    }

    /// <summary>
    /// Validates the uploaded wallet icons: each must be a PNG of its exact square size, and opting into
    /// custom icons requires at least the essential small sizes (16/32). Adds per-file ModelState errors
    /// and returns null on any failure; otherwise returns size->PNG bytes ready to store.
    /// </summary>
    private async Task<Dictionary<int, byte[]>?> ValidateIconsAsync(IconUploadModel icons)
    {
        var result = new Dictionary<int, byte[]>();
        foreach (var (size, file) in icons.Provided())
        {
            if (file.Length <= 0 || file.Length > IconSpec.MaxBytesPerFile)
            {
                ModelState.AddModelError($"icons.Png{size}",
                    $"The {size}x{size} icon is empty or too large (max {IconSpec.MaxBytesPerFile / 1024} KB).");
                continue;
            }

            byte[] bytes;
            using (var buffer = new MemoryStream())
            {
                await file.CopyToAsync(buffer);
                bytes = buffer.ToArray();
            }

            var error = IconValidation.ValidatePng(bytes, size);
            if (error is not null)
            {
                ModelState.AddModelError($"icons.Png{size}", $"The {size}x{size} icon: {error}");
                continue;
            }
            result[size] = bytes;
        }

        // If the customer supplied any icon, require the essential small sizes for a usable wallet brand.
        foreach (var required in IconSpec.RequiredSizes)
        {
            if (!result.ContainsKey(required))
            {
                ModelState.AddModelError($"icons.Png{required}",
                    $"A {required}x{required} icon is required when you upload custom wallet icons.");
            }
        }

        return ModelState.IsValid ? result : null;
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
        // Prefill the Dash masternode reward-split baseline (20 / 20 / 60) so the inputs render with
        // the canonical split. These are only meaningful on the Masternode family; the gating JS hides
        // the whole section otherwise, and Stage 4 treats an unchanged 20/20/60 as "use base default".
        form.Masternode.MinerRewardPercent = 20;
        form.Masternode.GovernanceRewardPercent = 20;
        form.Masternode.MasternodeRewardPercent = 60;
        return form;
    }

    /// <summary>
    /// TEST(e2e) helper: finalise a free Paid demo <see cref="Order"/> for the just-submitted request and
    /// queue the build, skipping checkout + payment. Mirrors the OrdersController GBP0 free-settle path so the
    /// downstream pipeline (queue -> in-app generation) is exercised unchanged. Guarded by the
    /// Testing:AutoCompleteOnSubmit flag at the only call site.
    /// </summary>
    /// <summary>Log every current ModelState error (field + message) at Warning, for diagnosing rejected submits.</summary>
    private void LogModelStateErrors(string stage)
    {
        var errs = ModelState
            .Where(kv => kv.Value is { Errors.Count: > 0 })
            .SelectMany(kv => kv.Value!.Errors.Select(e => $"{kv.Key}: {e.ErrorMessage}"))
            .ToList();
        logger.LogWarning("Coin submit rejected at {Stage} ({Count} error(s)): {Errors}",
            stage, errs.Count, string.Join(" | ", errs));
    }

    /// <summary>
    /// True only when the payment-skipping test auto-complete path is permitted: never in the
    /// Production environment (hard guard), and otherwise only when <c>Testing:AutoCompleteOnSubmit</c>
    /// is explicitly set true. This is the single authority for the seam so it can't be turned on by
    /// config alone in production.
    /// </summary>
    private bool IsAutoCompleteForTestEnabled()
        => IsAutoCompleteForTestEnabled(env.EnvironmentName, config.GetValue<bool>("Testing:AutoCompleteOnSubmit"));

    /// <summary>
    /// Pure predicate for the payment-skipping test auto-complete seam (separated for unit testing):
    /// a HARD no-op in the Production environment regardless of the flag, otherwise honours the flag.
    /// </summary>
    internal static bool IsAutoCompleteForTestEnabled(string? environmentName, bool flagEnabled)
    {
        if (string.Equals(environmentName, Microsoft.Extensions.Hosting.Environments.Production, StringComparison.Ordinal))
        {
            return false;
        }

        return flagEnabled;
    }

    private async Task<IActionResult> AutoCompleteForTestAsync(CoinRequest request)
    {
        // Defence in depth: even if reached directly, never settle a payment-free order in Production.
        if (env.IsProduction())
        {
            logger.LogError("AutoCompleteForTestAsync invoked in Production  -  refusing to settle a payment-free order for coin {CoinRequestId}.", request.Id);
            return RedirectToAction("Checkout", "Orders", new { coinRequestId = request.Id });
        }

        var now = DateTime.UtcNow;
        var order = new Order
        {
            OrderNumber = await orderNumbers.NextOrderNumberAsync(),
            OwnerUserId = UserId,
            CoinRequestId = request.Id,
            CreatedUtc = now,
            ProductCode = ProductCode.Demo,
            ModificationCount = 0,
            MaintenancePlan = MaintenancePlan.None,
            Coin = PaymentCoin.Bitcoin,
            SubtotalGbp = 0m,
            TotalGbp = 0m,
            ExpectedSatoshis = 0,
            Status = OrderStatus.Paid,
            PaidUtc = now,
        };
        order.InvoiceNumber = Services.Pricing.OrderNumberService.InvoiceNumber(order);
        order.ReceiptNumber = Services.Pricing.OrderNumberService.ReceiptNumber(order);
        order.Flags = order.BuildFlags();
        db.Orders.Add(order);

        db.PaymentRecords.Add(new PaymentRecord
        {
            CoinRequestId = request.Id,
            Provider = "TestAutoComplete",
            Amount = 0m,
            Status = "Succeeded",
            CreatedUtc = now,
        });

        request.Tier = CoinTier.Demo;
        request.Status = CoinRequestStatus.Queued;
        await db.SaveChangesAsync();

        await handoff.QueueAsync(request);

        notifications.EnqueueDiscord(request.Id, DiscordEvent.PaymentSettled,
            $" Payment confirmed for **{request.Name}** ({request.Ticker}). Queuing your build...");
        notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildQueued,
            $" **{request.Name}** ({request.Ticker}) is queued for build.");

        return RedirectToAction("Receipt", "Orders", new { id = order.Id });
    }

    // ---- Retry a Failed build for FREE (no new charge) ----
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Retry(int id)
    {
        var request = await GetOwnedRequest(id);
        if (request is null)
        {
            return NotFound();
        }

        // Only a Failed build that has been flagged free-to-retry may be re-queued without payment.
        // (The BuildWorker sets RetryAllowedFree and refunds any token when a build fails.)
        if (request.Status != CoinRequestStatus.Failed || !request.RetryAllowedFree)
        {
            TempData["Error"] = "This build can't be retried for free.";
            return RedirectToAction(nameof(Index));
        }

        // Re-queue with the same recipe, no new charge. Clear the free-retry flag and prior error.
        request.Status = CoinRequestStatus.Queued;
        request.RetryAllowedFree = false;
        request.LastBuildError = null;
        request.BuildStartedUtc = null;
        request.BuildFinishedUtc = null;
        await db.SaveChangesAsync();

        notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildQueued,
            $" Re-queued **{request.Name}** ({request.Ticker}) for a fresh build (free retry).");

        await handoff.QueueAsync(request);

        TempData["Message"] = "Your build has been re-queued. We won't charge you again for this attempt.";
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
            // Already paid/moving  -  nothing to restart.
            return RedirectToAction(nameof(Index));
        }

        var order = await GetLatestOrderAsync(request.Id);
        var coin = order?.Coin ?? PaymentCoin.Bitcoin;
        var allocation = await paymentService.RestartAsync(request, coin, order);
        switch (allocation.Outcome)
        {
            case AllocationOutcome.NotConfigured:
                TempData["Error"] = $"{CoinMeta.Name(coin)} payments are not configured yet. Please try again later.";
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
        var order = await GetLatestOrderAsync(request.Id);
        return Json(new
        {
            requestStatus = request.Status.ToString(),
            paymentStatus = intent?.Status.ToString(),
            received = intent?.ReceivedSatoshis ?? 0,
            expected = intent?.ExpectedSatoshis ?? order?.ExpectedSatoshis ?? 0,
            expiresUtc = intent?.ExpiresUtc,
            paid = request.Status is CoinRequestStatus.Queued or CoinRequestStatus.Building
                or CoinRequestStatus.Ready,
        });
    }

    private async Task<PayViewModel> BuildPayViewModel(CoinRequest request)
    {
        var intent = await paymentService.GetActiveIntentAsync(request.Id);
        var order = await GetLatestOrderAsync(request.Id);
        var paid = request.Status is CoinRequestStatus.Queued or CoinRequestStatus.Building
            or CoinRequestStatus.Ready;

        // The coin source of truth: the live intent, else the order's chosen coin, else Bitcoin.
        var coin = intent?.Coin ?? order?.Coin ?? PaymentCoin.Bitcoin;

        return new PayViewModel
        {
            Request = request,
            Intent = intent,
            Order = order,
            Coin = coin,
            Configured = paymentService.IsCoinConfigured(coin),
            // Amount source of truth: the live intent, else the order snapshot, else 0.
            ExpectedSatoshis = intent?.ExpectedSatoshis ?? order?.ExpectedSatoshis ?? 0,
            Paid = paid,
        };
    }

    private Task<Order?> GetLatestOrderAsync(int coinRequestId)
        => db.Orders
            .Where(o => o.CoinRequestId == coinRequestId && o.OwnerUserId == UserId)
            .OrderByDescending(o => o.CreatedUtc)
            .FirstOrDefaultAsync();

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

        // PhysicalFile streams straight from disk and owns its own stream lifetime (no CA2000),
        // supports range requests, and the path is system-generated + owner-scoped (resolved above).
        return PhysicalFile(fullPath, "application/octet-stream", artifact.FileName);
    }

    // ---- Download every finished artifact for one of MY coins as a single .zip ----
    public async Task<IActionResult> DownloadAll(int id)
    {
        // OWNER-GATED: only the owner's own coin (never trust the id alone)  -  mirrors Download.
        var request = await GetOwnedRequest(id);
        if (request is null)
        {
            return NotFound();
        }

        if (request.Status != CoinRequestStatus.Ready)
        {
            TempData["Message"] = "That coin is still building. Please check back shortly.";
            return RedirectToAction(nameof(Index));
        }

        // Live artifacts only (skip any past their 90-day demo window)  -  same expiry rule as Download.
        var now = DateTime.UtcNow;
        var artifacts = await db.BuildArtifacts
            .AsNoTracking()
            .Where(a => a.CoinRequestId == request.Id)
            .Where(a => a.ExpiresUtc == null || a.ExpiresUtc >= now)
            .OrderBy(a => a.FileName)
            .ToListAsync();

        if (artifacts.Count == 0)
        {
            TempData["Error"] = "There are no downloadable files for this coin.";
            return RedirectToAction(nameof(Index));
        }

        // Stream a single zip straight to the response  -  no temp file, no full-buffer in memory.
        var zipName = $"{Slug(request.Ticker ?? request.Name ?? "coin")}-all.zip";
        Response.ContentType = "application/zip";
        Response.Headers.ContentDisposition =
            $"attachment; filename=\"{zipName}\"";

        using (var zip = new System.IO.Compression.ZipArchive(
            Response.Body, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var artifact in artifacts)
            {
                var fullPath = handoff.ResolveOutputPath(artifact.RelativePath);
                if (!System.IO.File.Exists(fullPath))
                {
                    continue;
                }

                var entry = zip.CreateEntry(artifact.FileName,
                    System.IO.Compression.CompressionLevel.Fastest);
#pragma warning disable CA1849 // ZipArchiveEntry.Open has no async overload.
                await using var entryStream = entry.Open();
#pragma warning restore CA1849
                await using var fileStream = System.IO.File.OpenRead(fullPath);
                await fileStream.CopyToAsync(entryStream);
            }
        }

        return new EmptyResult();
    }

    /// <summary>A filesystem-safe slug for a zip filename (alnum/dash, collapsed).</summary>
    private static string Slug(string value)
    {
        var chars = value.Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray();
        var slug = new string(chars).Trim('-');
        while (slug.Contains("--"))
        {
            slug = slug.Replace("--", "-");
        }
        return string.IsNullOrEmpty(slug) ? "coin" : slug;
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
}
