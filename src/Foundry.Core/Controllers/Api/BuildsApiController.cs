using System.Text.Json;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Models.WhiteLabel;
using Foundry.Core.Services;
using Foundry.Core.Services.Recipe;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Controllers.Api;

/// <summary>
/// <c>/api/v1/builds</c>  -  submit and track coin builds, spending one prepaid build token each.
/// Reuses the website's build seam (RecipeAssembler -> engine validation -> CoinRequest -> BuildHandoff).
/// </summary>
[Route("api/v1/builds")]
public sealed class BuildsApiController(
    AppDbContext db,
    RecipeAssembler recipeAssembler,
    IRecipeValidationService recipeValidation,
    IBuildHandoff handoff,
    IOptions<WhiteLabelOptions> whiteLabelOptions,
    ILogger<BuildsApiController> logger) : ApiControllerBase(db)
{
    private readonly WhiteLabelOptions _wl = whiteLabelOptions.Value;

    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    /// <summary>Submit a recipe to build a coin. Spends one token. Honours an <c>Idempotency-Key</c> header.</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CoinRecipeForm? form, CancellationToken ct)
    {
        if (form is null)
        {
            return Problem(400, "build.invalid-body", "A foundry recipe JSON body is required.");
        }

        var reseller = await LoadResellerAsync(ct);
        if (reseller is null)
        {
            return Problem(403, "reseller.not-found", "Reseller account not found.");
        }

        // ---- Idempotency: a repeated key returns the original build, no double-spend. ----
        var idemKey = Request.Headers["Idempotency-Key"].ToString();
        if (!string.IsNullOrWhiteSpace(idemKey))
        {
            var prior = await Db.ApiIdempotencyRecords
                .FirstOrDefaultAsync(r => r.ResellerId == reseller.Id && r.IdempotencyKey == idemKey, ct);
            if (prior is not null)
            {
                var existing = await Db.CoinRequests.FirstOrDefaultAsync(r => r.Id == prior.CoinRequestId, ct);
                if (existing is not null)
                {
                    return Ok(ToDto(existing));
                }
            }
        }

        // ---- Rate limit: at most MaxBuildsPerWindow builds per rolling window per reseller. ----
        // Counted by funded-by-this-reseller builds created inside the window (idempotent replays
        // returned above, so they never count twice).
        var windowStart = DateTime.UtcNow.AddHours(-Math.Max(1, _wl.BuildWindowHours));
        var recentBuilds = await Db.CoinRequests.CountAsync(
            r => r.FundedByResellerId == reseller.Id && r.CreatedUtc >= windowStart, ct);
        if (recentBuilds >= Math.Max(1, _wl.MaxBuildsPerWindow))
        {
            return Problem(429, "builds.rate-limited",
                $"Build rate limit reached: at most {_wl.MaxBuildsPerWindow} builds per {_wl.BuildWindowHours}h. " +
                "Please wait before submitting another build.");
        }

        // ---- Validate the recipe against the real engine before committing anything. ----
        string recipeJson;
        try
        {
            recipeJson = recipeAssembler.BuildJson(form);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Reseller {ResellerId} sent an unassemblable recipe", reseller.Id);
            return Problem(400, "build.recipe-invalid", "The recipe could not be assembled: " + ex.Message);
        }

        var validation = recipeValidation.Validate(recipeJson);
        if (!validation.IsValid)
        {
            var detail = string.Join("; ", validation.Errors.Select(e => $"{e.Code}: {e.Message}"));
            return Problem(400, "build.recipe-rejected", "The recipe was rejected by the build engine: " + detail);
        }

        // ---- Require + atomically spend one token. ----
        if (reseller.TokenBalance < 1)
        {
            return Problem(402, "credits.insufficient",
                "No build tokens remaining. Buy a credit pack before submitting builds.");
        }

        // Serializable transaction so concurrent builds cannot both spend the last token.
        await using var tx = await Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);

        // Re-read inside the transaction to get the authoritative balance.
        var locked = await Db.Resellers.FirstAsync(r => r.Id == reseller.Id, ct);
        if (locked.TokenBalance < 1)
        {
            await tx.RollbackAsync(ct);
            return Problem(402, "credits.insufficient", "No build tokens remaining.");
        }

        var request = new CoinRequest
        {
            OwnerUserId = locked.OwnerUserId,
            CreatedUtc = DateTime.UtcNow,
            Status = CoinRequestStatus.Queued,
            Tier = CoinTier.Paid,
            // Token-funded API build: refund the token if it fails, and jump the build queue.
            FundedByResellerId = locked.Id,
            IsPriority = true,
            Name = form.Identity.Name,
            Ticker = form.Identity.Ticker,
            PszTimestamp = form.Identity.PszTimestamp,
            Algorithm = form.CoinType.Algorithm,
            GenesisRewardSatoshis = form.GenesisRewardSatoshis,
            RecipeJson = JsonSerializer.Serialize(form, RecipeFormJson),
        };
        Db.CoinRequests.Add(request);
        await Db.SaveChangesAsync(ct); // assigns request.Id

        locked.TokenBalance -= 1;
        Db.CreditLedgerEntries.Add(new CreditLedgerEntry
        {
            ResellerId = locked.Id,
            Delta = -1,
            Kind = CreditLedgerKind.Spend,
            BalanceAfter = locked.TokenBalance,
            RelatedCoinRequestId = request.Id,
            Notes = string.IsNullOrWhiteSpace(idemKey) ? "API build" : $"API build (idem {idemKey})",
            CreatedUtc = DateTime.UtcNow,
        });

        if (!string.IsNullOrWhiteSpace(idemKey))
        {
            Db.ApiIdempotencyRecords.Add(new ApiIdempotencyRecord
            {
                ResellerId = locked.Id,
                IdempotencyKey = idemKey,
                CoinRequestId = request.Id,
                CreatedUtc = DateTime.UtcNow,
            });
        }

        await Db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // Hand off to the build engine outside the transaction (writes the intake artifact).
        await handoff.QueueAsync(request, ct);

        logger.LogInformation("Reseller {ResellerId} spent 1 token on build {RequestId} ({Name}); balance {Balance}",
            locked.Id, request.Id, request.Name, locked.TokenBalance);

        return CreatedAtAction(nameof(GetById), new { id = request.Id }, ToDto(request));
    }

    /// <summary>List this reseller's builds (most recent first).</summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var builds = await Db.CoinRequests
            .Where(r => r.OwnerUserId == OwnerUserId)
            .OrderByDescending(r => r.CreatedUtc)
            .Include(r => r.Artifacts)
            .ToListAsync(ct);
        return Ok(builds.Select(ToDto));
    }

    /// <summary>Get one build's status (and genesis/flags once known).</summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct)
    {
        var build = await Db.CoinRequests
            .Include(r => r.Artifacts)
            .FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == OwnerUserId, ct);
        return build is null
            ? Problem(404, "build.not-found", "No such build for this reseller.")
            : Ok(ToDto(build));
    }

    /// <summary>
    /// Build log + per-attempt history for one of this reseller's builds. Owner-gated exactly like
    /// <see cref="GetById"/>. Returns metadata plus a TAIL of the latest log by default; pass
    /// <c>?full=true</c> to include the whole log text.
    /// </summary>
    [HttpGet("{id:int}/log")]
    public async Task<IActionResult> Log(int id, [FromQuery] bool full, CancellationToken ct)
    {
        var build = await Db.CoinRequests
            .FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == OwnerUserId, ct);
        if (build is null)
        {
            return Problem(404, "build.not-found", "No such build for this reseller.");
        }

        var runs = await Db.BuildRuns
            .Where(b => b.CoinRequestId == build.Id)
            .OrderByDescending(b => b.Attempt)
            .ThenByDescending(b => b.Id)
            .Select(b => new
            {
                attempt = b.Attempt,
                outcome = b.Outcome.ToString(),
                startedUtc = b.StartedUtc,
                finishedUtc = b.FinishedUtc,
                error = b.Error,
                logLength = b.Log == null ? 0 : b.Log.Length,
            })
            .ToListAsync(ct);

        // Owner-facing channel: sanitise the operator-internal log exactly like the web Details view,
        // so resellers never receive absolute paths / host / server / provisioning detail via the API.
        var log = Foundry.Core.Services.Build.BuildLogSanitizer.Sanitize(build.BuildLog) ?? string.Empty;
        // Default to a tail of the log (last 4 KB); ?full=true returns the whole thing.
        const int tail = 4096;
        var body = full || log.Length <= tail ? log : log[^tail..];

        return Ok(new
        {
            id = build.Id,
            status = build.Status.ToString(),
            lastBuildError = Foundry.Core.Services.Build.BuildLogSanitizer.Sanitize(build.LastBuildError),
            runs,
            log = body,
        });
    }

    /// <summary>Download the build artifact (zip) when the build is Ready.</summary>
    [HttpGet("{id:int}/download")]
    public async Task<IActionResult> Download(int id, CancellationToken ct)
    {
        var build = await Db.CoinRequests
            .Include(r => r.Artifacts)
            .FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == OwnerUserId, ct);
        if (build is null)
        {
            return Problem(404, "build.not-found", "No such build for this reseller.");
        }
        if (build.Status != CoinRequestStatus.Ready)
        {
            return Problem(409, "build.not-ready", $"Build is {build.Status}; the artifact is not ready yet.");
        }

        var artifact = build.Artifacts.OrderByDescending(a => a.CreatedUtc).FirstOrDefault();
        if (artifact is null)
        {
            return Problem(404, "build.no-artifact", "No artifact recorded for this build.");
        }

        // CA3003: the path is resolved from a DB-stored artifact record scoped to this reseller's own
        // build (filtered by OwnerUserId above)  -  never raw client-supplied path text.
#pragma warning disable CA3003
        var fullPath = handoff.ResolveOutputPath(artifact.RelativePath);
        if (!System.IO.File.Exists(fullPath))
        {
            return Problem(404, "build.artifact-missing", "The artifact is no longer available on disk.");
        }

        // PhysicalFile owns its own stream lifetime (no CA2000) and supports range requests.
        return PhysicalFile(fullPath, "application/octet-stream", artifact.FileName);
#pragma warning restore CA3003
    }

    private static object ToDto(CoinRequest r) => new
    {
        id = r.Id,
        name = r.Name,
        ticker = r.Ticker,
        status = r.Status.ToString(),
        tier = r.Tier.ToString(),
        algorithm = r.Algorithm,
        createdUtc = r.CreatedUtc,
        buildStartedUtc = r.BuildStartedUtc,
        buildFinishedUtc = r.BuildFinishedUtc,
        lastBuildError = r.LastBuildError,
        logUrl = $"/api/v1/builds/{r.Id}/log",
        artifacts = r.Artifacts.Select(a => new
        {
            a.Id,
            a.FileName,
            a.SizeBytes,
            a.CreatedUtc,
            a.ExpiresUtc,
            downloadUrl = $"/api/v1/builds/{r.Id}/download",
        }),
    };
}
