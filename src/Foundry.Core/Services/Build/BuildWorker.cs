using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Models.WhiteLabel;
using Foundry.Core.Services.Build.Compile;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Recipe;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build;

/// <summary>
/// The in-app build scheduler. Replaces the folder-watching <c>BuildStatusPoller</c>: rather than
/// waiting for an external engine to drop artifacts, this worker generates coin source IN-PROCESS
/// using the Forge foundry library, then zips it as the downloadable artifact.
///
/// Per cycle it claims the oldest <see cref="CoinRequestStatus.Queued"/> request (atomic claim ->
/// <see cref="CoinRequestStatus.Building"/>), runs the pipeline (assemble recipe -> validate -> ensure
/// base tree -> generate -> zip), then sets <see cref="CoinRequestStatus.Ready"/> with a
/// <see cref="BuildArtifact"/>, or <see cref="CoinRequestStatus.Failed"/> with a clear error. It also
/// reclaims builds stuck in Building and emits a daily queue-health line.
/// </summary>
public sealed class BuildWorker(
    IServiceScopeFactory scopeFactory,
    BaseTreeProvider baseTrees,
    IGenerationRunner runner,
    IOptionsMonitor<BuildEngineOptions> engineOptions,
    IOptionsMonitor<BuildFolderOptions> buildFolders,
    IOptionsMonitor<CompileOptions> compileOptions,
    NotificationDispatcher notifications,
    Foundry.Core.Services.Diagnostics.IWorkerHeartbeatRegistry heartbeats,
    ILogger<BuildWorker> logger) : BackgroundService
{
    /// <summary>The worker name reported to the heartbeat registry (admin "Worker health" board).</summary>
    private const string HeartbeatName = "BuildWorker";

    private static readonly TimeSpan DemoArtifactLifetime = TimeSpan.FromDays(90);

    /// <summary>
    /// Serialises the in-process GENERATION phase (recipe assemble -> base-tree ensure -> Forge generate ->
    /// genesis mine -> source zip) across concurrent build lanes. Generation shares the singleton Forge
    /// runner and can clone a shared base tree, so it must not overlap; the long COMPILE phase that
    /// follows runs unguarded, so multiple lanes' compiles overlap across boxes (the actual throughput win).
    /// </summary>
    private static readonly SemaphoreSlim GenerationGate = new(1, 1);

    /// <summary>
    /// Serialises the atomic Queued->Building claim across independent lanes so two lanes never issue the
    /// claim write concurrently (avoids SQLite write contention / double-claim races). The claim is a quick
    /// DB write, so this gate costs almost nothing while the long build runs entirely outside it.
    /// </summary>
    private static readonly SemaphoreSlim ClaimGate = new(1, 1);

    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private DateTime _lastSweepUtc = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var poll = TimeSpan.FromSeconds(Math.Max(1, engineOptions.CurrentValue.PollIntervalSeconds));

        var lanes = compileOptions.CurrentValue.EffectiveLanes();
        // Lane count is bounded by the box pool; honour an explicit MaxConcurrent when no pool is configured.
        // MaxConcurrent==0 means "no in-app build lanes": the worker claims/builds NOTHING and every request is
        // routed to a remote agent by the BuildScheduler (the single-box loopback-agent topology). This stops
        // the worker racing the scheduler for unassigned Queued rows (which double-built the same coin).
        // >0 keeps N local lanes (legacy single-box behaviour). The maintenance loop (stuck-reclaim + daily
        // sweep) always runs regardless.
        var laneCount = lanes.Count > 1
            ? lanes.Count
            : engineOptions.CurrentValue.MaxConcurrent;

        // HONOR THE ADMIN MASTER SWITCH: if the Internal "in-app library" server is disabled on
        // /Admin/RemoteServers, the in-app BuildWorker must claim/build NOTHING  -  every request routes to a
        // remote agent (the loopback-agent topology). Previously only BuildEngine:MaxConcurrent=0 did this, so
        // the admin toggle was silently ignored and the worker raced the scheduler, producing source-only
        // (no-wallet) builds. The toggle now wins: disabled Internal => 0 lanes, regardless of MaxConcurrent.
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var internalEnabled = db.RemoteServers
                .Where(s => s.Kind == RemoteServerKind.Internal)
                .Select(s => (bool?)s.Enabled)
                .FirstOrDefault();
            if (internalEnabled == false)
            {
                laneCount = 0;
                logger.LogInformation(
                    "In-app library is DISABLED in admin (RemoteServers)  -  running 0 build lanes; all builds route to remote agents.");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Could not read Internal server enabled-state at startup; using configured lane count {LaneCount}.", laneCount);
        }

        logger.LogInformation(
            "BuildWorker started: engine {EngineState}, poll {Poll}s, {LaneCount} INDEPENDENT compile lanes [{Boxes}].",
            runner.EngineAvailable ? "available" : "UNAVAILABLE (jobs will fail with a clear message)",
            poll.TotalSeconds, laneCount,
            string.Join(", ", Enumerable.Range(0, laneCount).Select(i => lanes[i % lanes.Count]).Select(l => l.IsSsh ? $"ssh:{l.Ssh.Host}" : "local")));

        // Each lane is an INDEPENDENT worker that pulls its next job the moment its current one finishes  -
        // a fast-failing lane never waits on a slow one (the old per-cycle Task.WhenAll barrier left a box
        // idle behind the slowest coin). A separate maintenance loop reclaims stuck builds + the daily sweep.
        var laneTasks = Enumerable.Range(0, laneCount)
            .Select(i => LaneLoopAsync(lanes[i % lanes.Count], i, poll, stoppingToken))
            .Append(MaintenanceLoopAsync(poll, stoppingToken))
            .ToArray();

        await Task.WhenAll(laneTasks);
    }

    /// <summary>
    /// One independent build lane (box): continuously claim the next Queued job (under the claim gate) and
    /// build it on this lane, then immediately loop for the next. Backs off a poll interval when the queue
    /// is empty or after an unexpected error. Never throws out of the loop.
    /// </summary>
    private async Task LaneLoopAsync(CompileOptions lane, int laneIndex, TimeSpan poll, CancellationToken ct)
    {
        var label = lane.IsSsh ? $"ssh:{lane.Ssh.Host}" : "local";
        while (!ct.IsCancellationRequested)
        {
            try
            {
                int? claimedId;
                await ClaimGate.WaitAsync(ct);
                try
                {
                    claimedId = await ClaimNextAsync(ct);
                }
                finally
                {
                    ClaimGate.Release();
                }

                if (claimedId is null)
                {
                    heartbeats.Beat(HeartbeatName, $"idle (lane {label}, queue empty)");
                    await Task.Delay(poll, ct); // queue empty  -  back off, then re-check
                    continue;
                }

                heartbeats.Beat(HeartbeatName, $"working: req-{claimedId.Value} (lane {label})");
                await ProcessClaimAsync(claimedId.Value, lane, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "BuildWorker lane {Lane} (#{Index}) failed", label, laneIndex);
                heartbeats.Error(HeartbeatName, $"lane {label}: {ex.Message}");
                notifications.EnqueueSlack(SlackChannelKind.Systems, $"BuildWorker lane {label} failed: {ex.Message}", NotificationSeverity.Error);
                try { await Task.Delay(poll, ct); } catch (OperationCanceledException) { break; } // avoid a hot error loop
            }
        }
    }

    /// <summary>Periodic maintenance: reclaim stuck builds + emit the daily queue-health line.</summary>
    private async Task MaintenanceLoopAsync(TimeSpan poll, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(poll);
        do
        {
            try
            {
                await ReclaimStuckAsync(ct);
                await MaybeDailySweepAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "BuildWorker maintenance failed");
                notifications.EnqueueSlack(SlackChannelKind.Systems, $"BuildWorker maintenance failed: {ex.Message}", NotificationSeverity.Error);
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>Build one claimed request on its assigned lane, then run the post-terminal accounting.</summary>
    private async Task ProcessClaimAsync(int requestId, CompileOptions lane, CancellationToken ct)
    {
        await BuildAsync(requestId, lane, ct);

        // Build correctness: a Failed build must never burn a token / finalise a retail charge.
        // Refund a token-funded build (idempotently) and mark it free-to-retry. Runs in its own
        // scope reading the now-persisted status, so it covers every failure path in BuildAsync.
        await CompensateIfFailedAsync(requestId, ct);

        // Scheduler accounting: if this request was assigned to the Internal box by the BuildScheduler,
        // release its slot now that the build has finished (Ready/Failed/parked). Unassigned legacy
        // builds were never counted, so this is a no-op for them.
        await ReleaseInternalSlotAsync(requestId, ct);
    }

    /// <summary>
    /// Decrement the Internal box's <see cref="RemoteServer.InFlight"/> for a finished request that the
    /// scheduler had assigned to it. One guarded <c>ExecuteUpdateAsync</c> (InFlight &gt; 0), idempotent
    /// per request: clearing <see cref="CoinRequest.AssignedServerId"/> as part of the same atomic update
    /// guarantees the slot is released at most once even if the cycle re-observes the row. Never throws
    /// out of the loop.
    /// </summary>
    private async Task ReleaseInternalSlotAsync(int requestId, CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var assignedServerId = await db.CoinRequests
                .Where(r => r.Id == requestId
                            && r.AssignmentKind == "Internal"
                            && r.AssignedServerId != null
                            && (r.Status == CoinRequestStatus.Ready
                                || r.Status == CoinRequestStatus.Failed
                                || r.Status == CoinRequestStatus.Expired))
                .Select(r => r.AssignedServerId)
                .FirstOrDefaultAsync(ct);

            if (assignedServerId is not { } serverId)
            {
                return; // not an internally-assigned terminal request (or already released)
            }

            // Atomically clear the assignment so a re-observed row can't double-release the slot.
            var cleared = await db.CoinRequests
                .Where(r => r.Id == requestId && r.AssignmentKind == "Internal")
                .ExecuteUpdateAsync(r => r.SetProperty(x => x.AssignmentKind, "Internal-done"), ct);

            if (cleared > 0)
            {
                await db.RemoteServers
                    .Where(s => s.Id == serverId && s.InFlight > 0)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.InFlight, x => x.InFlight - 1), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Releasing the Internal build slot for request {RequestId} threw", requestId);
            notifications.OpsError(SlackChannelKind.Systems, $"build slot release for req-{requestId} threw", ex);
        }
    }

    /// <summary>
    /// After a build attempt, if the request ended <see cref="CoinRequestStatus.Failed"/>: refund the
    /// build token to the funding reseller (a <see cref="CreditLedgerKind.Refund"/> ledger entry,
    /// +1 to <see cref="Reseller.TokenBalance"/>) IDEMPOTENTLY  -  guarded by an existing Refund entry
    /// for this request  -  and flag <see cref="CoinRequest.RetryAllowedFree"/> so the customer can
    /// re-queue without a new charge. Retail (non-token) builds just get the free-retry flag; their
    /// paid order is never re-charged. Never throws out of the build loop.
    /// </summary>
    private async Task CompensateIfFailedAsync(int requestId, CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var request = await db.CoinRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
            if (request is null || request.Status != CoinRequestStatus.Failed)
            {
                return;
            }

            var changed = false;

            // Free-retry entitlement (idempotent flag).
            if (!request.RetryAllowedFree)
            {
                request.RetryAllowedFree = true;
                changed = true;
            }

            // Token refund for token-funded (API) builds, once only.
            if (request.FundedByResellerId is { } resellerId)
            {
                var alreadyRefunded = await db.CreditLedgerEntries.AnyAsync(
                    l => l.Kind == CreditLedgerKind.Refund && l.RelatedCoinRequestId == request.Id, ct);

                if (!alreadyRefunded)
                {
                    var reseller = await db.Resellers.FirstOrDefaultAsync(r => r.Id == resellerId, ct);
                    if (reseller is not null)
                    {
                        reseller.TokenBalance += 1;
                        db.CreditLedgerEntries.Add(new CreditLedgerEntry
                        {
                            ResellerId = reseller.Id,
                            Delta = 1,
                            Kind = CreditLedgerKind.Refund,
                            BalanceAfter = reseller.TokenBalance,
                            RelatedCoinRequestId = request.Id,
                            Notes = $"Refund: build {request.Id} failed",
                            CreatedUtc = DateTime.UtcNow,
                        });
                        changed = true;
                        logger.LogInformation(
                            "Refunded 1 token to reseller {ResellerId} for failed build {RequestId} (balance {Balance})",
                            reseller.Id, request.Id, reseller.TokenBalance);
                    }
                }
            }

            if (changed)
            {
                await db.SaveChangesAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed-build compensation threw for request {RequestId}", requestId);
            notifications.OpsError(SlackChannelKind.Systems, $"failed-build compensation for req-{requestId} threw", ex);
        }
    }

    /// <summary>
    /// Atomically claim the oldest Queued request: flip to Building, stamp BuildStartedUtc, bump
    /// BuildAttempts. Returns the claimed id, or null if the queue is empty.
    ///
    /// The claim is narrowed to requests that are Queued AND either UNASSIGNED (<c>AssignedServerId</c>
    /// null) OR assigned to the Internal box. This keeps the BuildWorker the single owner of EXECUTING
    /// internal builds: the additive <see cref="BuildScheduler"/> assigns Remote builds to other rows
    /// (and dispatches them itself), so the worker never picks those up. With zero remote servers / no
    /// scheduler, every request is unassigned and runs internally exactly as before.
    ///
    /// The claim is a single WHERE-guarded <c>ExecuteUpdateAsync</c> (server-side UPDATE) whose
    /// affected-row count decides the winner  -  so two workers (or instances) can NEVER both claim the
    /// same row, with no read-modify-write window. The in-process <c>ClaimGate</c> semaphore is only a
    /// throughput optimisation, not the correctness mechanism.
    /// </summary>
    private async Task<int?> ClaimNextAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // The Internal box id (the in-app library). Null if not yet seeded  -  then we run only unassigned.
        var internalId = await db.RemoteServers
            .Where(s => s.Kind == RemoteServerKind.Internal)
            .Select(s => (int?)s.Id)
            .FirstOrDefaultAsync(ct);

        // Between selecting the oldest candidate and atomically claiming it, another worker may win;
        // walk to the next candidate a few times rather than giving up the whole cycle.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            // Priority (reseller/API) builds jump the queue ahead of retail, then oldest-first. Only
            // claim requests this worker owns: unassigned, or explicitly assigned to the Internal box.
            var candidate = await db.CoinRequests
                .Where(r => r.Status == CoinRequestStatus.Queued
                            && (r.AssignedServerId == null
                                || (internalId != null && r.AssignedServerId == internalId)))
                .OrderByDescending(r => r.IsPriority)
                .ThenBy(r => r.CreatedUtc)
                .Select(r => new { r.Id, r.Name, r.Ticker })
                .FirstOrDefaultAsync(ct);

            if (candidate is null)
            {
                return null; // queue empty
            }

            var now = DateTime.UtcNow;
            var claimed = await db.CoinRequests
                .Where(r => r.Id == candidate.Id && r.Status == CoinRequestStatus.Queued)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, CoinRequestStatus.Building)
                    .SetProperty(r => r.BuildStartedUtc, now)
                    .SetProperty(r => r.BuildFinishedUtc, (DateTime?)null)
                    .SetProperty(r => r.LastBuildError, (string?)null)
                    .SetProperty(r => r.BuildAttempts, r => r.BuildAttempts + 1), ct);

            if (claimed == 0)
            {
                continue; // another worker won this row between the read and the update  -  try the next
            }

            logger.LogInformation("Claimed request {RequestId} for build", candidate.Id);
            notifications.EnqueueDiscord(candidate.Id, DiscordEvent.BuildStarted,
                $" Build started for **{candidate.Name}** ({candidate.Ticker})...");
            return candidate.Id;
        }

        return null;
    }

    /// <summary>Full per-job pipeline. One job failing never throws out of the loop.</summary>
    private async Task BuildAsync(int requestId, CompileOptions lane, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var validation = scope.ServiceProvider.GetRequiredService<IRecipeValidationService>();
        var assembler = scope.ServiceProvider.GetRequiredService<RecipeAssembler>();

        var request = await db.CoinRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            return;
        }

        var log = new StringBuilder();
        log.AppendLine($"=== Build of request {request.Id} '{request.Name}' ({request.Ticker})  -  {DateTime.UtcNow:O} ===");

        // Generation (steps 1-6) is serialised across lanes via the gate; the compile (step 6b) is not.
        await GenerationGate.WaitAsync(ct);
        var genGateReleased = false;
        void ReleaseGenGate()
        {
            if (!genGateReleased)
            {
                genGateReleased = true;
                GenerationGate.Release();
            }
        }

        string? workTree = null;
        try
        {
            // 1) Assemble the canonical recipe from the stored form.
            CoinRecipeForm form;
            if (string.IsNullOrWhiteSpace(request.RecipeJson))
            {
                Fail(request, log, "request has no stored recipe (RecipeJson is empty)");
                await db.SaveChangesAsync(ct);
                return;
            }

            try
            {
                form = JsonSerializer.Deserialize<CoinRecipeForm>(request.RecipeJson, RecipeFormJson) ?? new CoinRecipeForm();
            }
            catch (JsonException ex)
            {
                Fail(request, log, "stored recipe is not valid JSON: " + ex.Message);
                await db.SaveChangesAsync(ct);
                return;
            }

            var recipeJson = assembler.BuildJson(form);
            log.AppendLine($"Assembled recipe ({recipeJson.Length} chars) for base '{form.CoinType.Base}'.");

            // 2) Validate via the real engine validator.
            var vr = validation.Validate(recipeJson);
            if (!vr.IsValid)
            {
                var errs = string.Join("; ", vr.Errors.Select(e => $"{e.Code}: {e.Message}"));
                Fail(request, log, "recipe rejected by engine validator: " + errs);
                await db.SaveChangesAsync(ct);
                return;
            }
            log.AppendLine("Recipe passed engine validation.");

            // 3) Ensure the base source tree (clone if authorised/absent).
            var baseName = form.CoinType.Base;
            var basePath = await baseTrees.EnsureBaseTreeAsync(baseName, log, ct);
            if (basePath is null)
            {
                Fail(request, log, $"automated build for base '{baseName}' is not yet available (no source tree configured for this coin family)");
                await db.SaveChangesAsync(ct);
                return;
            }

            // 4) Generate into a per-job work dir.
            var engine = engineOptions.CurrentValue;
            workTree = Path.Combine(engine.WorkDir, $"req-{request.Id}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(workTree);

            notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildProgress,
                $" **{request.Name}** ({request.Ticker})  -  generating source & mining genesis...");

            var outcome = runner.Generate(recipeJson, basePath, workTree);
            log.Append(outcome.Log);

            if (!outcome.Success || outcome.OutputDirectory is null)
            {
                var diag = outcome.Diagnostics.Count > 0 ? string.Join("; ", outcome.Diagnostics) : "generation failed";
                Fail(request, log, diag);
                TryDelete(workTree);
                await db.SaveChangesAsync(ct);
                return;
            }

            // 4b) Brand the wallet with the customer's uploaded icons (PAID tier only), BEFORE zipping so
            //     BOTH the delivered source and the compiled wallets carry their icons. Best-effort.
            if (request.Tier == CoinTier.Paid && request.HasCustomIcons)
            {
                var iconInjector = scope.ServiceProvider.GetRequiredService<Foundry.Core.Services.Build.Icons.IconInjector>();
                iconInjector.Inject(request.Id, form.CoinType?.Base, outcome.OutputDirectory, log);
            }

            // 5) Zip the generated tree as the downloadable artifact.
            var binaryName = string.IsNullOrWhiteSpace(form.Branding.BinaryName)
                ? Sanitize(form.Identity.Name)
                : Sanitize(form.Branding.BinaryName);
            if (string.IsNullOrWhiteSpace(binaryName))
            {
                binaryName = $"coin{request.Id}";
            }

            var outputRoot = buildFolders.Get("BuildOutput").Path;
            var artifactDir = Path.Combine(outputRoot, request.Id.ToString());
            Directory.CreateDirectory(artifactDir);
            var zipName = $"{binaryName}-src.zip";
            var zipPath = Path.Combine(artifactDir, zipName);
            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }

            log.AppendLine($"Zipping generated tree -> {zipPath} ...");
#pragma warning disable CA1849 // ZipFile.CreateFromDirectory has no async overload.
            ZipFile.CreateFromDirectory(outcome.OutputDirectory, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
#pragma warning restore CA1849
            var zipSize = new FileInfo(zipPath).Length;
            log.AppendLine($"Artifact written: {zipName} ({zipSize:N0} bytes).");

            // 6) Record the source artifact. The coin stays Building until the post-build compile
            //    finishes  -  it is only marked Ready once the wallets are done (no premature "Ready").
            if (outcome.Genesis.Count > 0)
            {
                log.AppendLine("Mined genesis:");
                foreach (var g in outcome.Genesis)
                {
                    log.AppendLine("  " + g);
                }
            }

            db.BuildArtifacts.Add(new BuildArtifact
            {
                CoinRequestId = request.Id,
                FileName = zipName,
                RelativePath = Path.GetRelativePath(outputRoot, zipPath).Replace('\\', '/'),
                SizeBytes = zipSize,
                CreatedUtc = DateTime.UtcNow,
                ExpiresUtc = request.Tier == CoinTier.Demo ? DateTime.UtcNow.Add(DemoArtifactLifetime) : null,
            });
            request.LastBuildError = null;
            request.BuildLog = Truncate(log.ToString());
            await db.SaveChangesAsync(ct);

            notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildProgress,
                $" **{request.Name}** ({request.Ticker})  -  genesis mined, source generated. Compiling wallets...");

            // Generation is done  -  release the gate so another lane can generate while THIS lane compiles
            // (compilation, the long stage, runs concurrently across boxes below).
            ReleaseGenGate();

            // 6b) Post-build steps (GitHub repo provisioning, wallet compilation, ...) run while the
            //     generated source tree is still on disk. Each is resilient and idempotent; a step
            //     failure must not undo the Ready status. Resolved from this job's scope.
            var postSteps = scope.ServiceProvider.GetServices<IPostBuildStep>().ToList();
            if (postSteps.Count > 0)
            {
                var ctx = new PostBuildContext(request, form, outcome.OutputDirectory, outputRoot, artifactDir, binaryName, log, lane);
                foreach (var step in postSteps)
                {
                    try
                    {
                        await step.RunAsync(ctx, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Post-build step {Step} threw for request {RequestId}", step.GetType().Name, request.Id);
                        log.AppendLine($"POST-BUILD STEP {step.GetType().Name} failed: {ex.Message}");
                        notifications.OpsError(SlackChannelKind.Forge, $"post-build step {step.GetType().Name} for req-{request.Id} ({request.Ticker}) threw", ex);
                    }
                }
            }

            // 6c) All stages complete (generate -> genesis -> compile)  -  NOW the coin is fully Ready.
            //     (Status was Building throughout, so the site never shows Ready while wallets compile.)
            request.Status = CoinRequestStatus.Ready;
            request.LastBuildError = null;
            request.BuildFinishedUtc = DateTime.UtcNow;
            request.BuildLog = Truncate(log.ToString());
            RecordRun(request, CoinRequestStatus.Ready, log, error: null);
            await db.SaveChangesAsync(ct);

            notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildSucceeded,
                $" **{request.Name}** ({request.Ticker}) built successfully  -  your downloads are ready.");

            // 7) Delete the unzipped work tree (keep only the zip) to save disk.
            TryDelete(workTree);

            logger.LogInformation("Request {RequestId} built -> Ready ({Zip}, {Size} bytes)", request.Id, zipName, zipSize);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Build of request {RequestId} threw", requestId);
            log.AppendLine("EXCEPTION: " + ex.Message);
            request.Status = CoinRequestStatus.Failed;
            request.LastBuildError = ex.Message;
            request.BuildFinishedUtc = DateTime.UtcNow;
            request.BuildLog = Truncate(log.ToString());
            // Per-attempt history: record this failed attempt (additive to the snapshot).
            RecordRun(request, CoinRequestStatus.Failed, log, ex.Message);
            if (workTree is not null)
            {
                TryDelete(workTree);
            }
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (Exception saveEx)
            {
                logger.LogError(saveEx, "Failed to persist Failed status for request {RequestId}", requestId);
                notifications.OpsError(SlackChannelKind.Stack, $"persist Failed status for req-{requestId} failed", saveEx);
            }

            // Discord is user-facing: never leak the raw exception. Slack (#forge-errors) keeps the raw.
            notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildFailed,
                $" Build of **{request.Name}** ({request.Ticker}) failed: {UserMessage.Sanitize(ex.Message)}");
            notifications.EnqueueSlack(SlackChannelKind.Forge,
                $"[internal] build req-{requestId} threw: {ex.Message}", NotificationSeverity.Error);
        }
        finally
        {
            // Safety net: release the generation gate on any early return/exception during generation
            // (it's a no-op if generation already released it before the compile stage).
            ReleaseGenGate();
        }
    }

    private void Fail(CoinRequest request, StringBuilder log, string error)
    {
        log.AppendLine("FAILED: " + error);
        request.Status = CoinRequestStatus.Failed;
        request.LastBuildError = error;
        request.BuildFinishedUtc = DateTime.UtcNow;
        request.BuildLog = Truncate(log.ToString());
        // Per-attempt history: record this failed attempt (additive to the snapshot). The run is
        // attached to the tracked request and persists on the SaveChangesAsync that follows each Fail.
        RecordRun(request, CoinRequestStatus.Failed, log, error);
        logger.LogWarning("Request {RequestId} failed: {Error}", request.Id, error);

        // Best-effort: notify the owner's Discord channel and the ops Forge channel. Every Fail() is
        // immediately followed by a SaveChangesAsync, so the terminal state is persisted right after this.
        //
        // CRITICAL-ERROR SEAM (for Mark): today every failure pings the user's Discord with a sanitized
        // message. When the "critical, user must act now" set is defined, classify `error` here (e.g. a
        // CoinFailureKind/severity) and only EnqueueDiscord for the critical kinds  -  route the rest to
        // Slack-only. The Slack #forge-errors line below should ALWAYS fire regardless (ops sees all).
        notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildFailed,
            $" Build of **{request.Name}** ({request.Ticker}) failed: {UserMessage.Sanitize(error)}");
        notifications.EnqueueSlack(SlackChannelKind.Forge,
            $"[internal] build req-{request.Id} ({request.Ticker}) failed: {error}", NotificationSeverity.Error);
    }

    /// <summary>
    /// Append a terminal <see cref="BuildRun"/> to the request's history for the current attempt.
    /// Captures the attempt number, outcome, this run's timings, the (same-truncation) log and error.
    /// Server fields stay null until a later stage wires build servers. The row is attached to the
    /// tracked request graph and saved by the same <c>db.SaveChangesAsync</c> the worker already issues.
    /// </summary>
    private static void RecordRun(CoinRequest request, CoinRequestStatus outcome, StringBuilder log, string? error)
    {
        request.Runs.Add(new BuildRun
        {
            CoinRequestId = request.Id,
            Attempt = request.BuildAttempts,
            Outcome = outcome,
            StartedUtc = request.BuildStartedUtc ?? request.BuildFinishedUtc ?? DateTime.UtcNow,
            FinishedUtc = request.BuildFinishedUtc ?? DateTime.UtcNow,
            Log = Truncate(log.ToString()),
            Error = error,
            AssignedServerId = null,
            ServerName = null,
        });
    }

    /// <summary>Reclaim builds stuck in Building past the threshold; park as Failed once attempts are exhausted.</summary>
    private async Task ReclaimStuckAsync(CancellationToken ct)
    {
        var engine = engineOptions.CurrentValue;
        var cutoff = DateTime.UtcNow.AddMinutes(-Math.Max(1, engine.RetryStuckBuildsAfterMinutes));

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var stuck = await db.CoinRequests
            .Where(r => r.Status == CoinRequestStatus.Building
                        && r.BuildStartedUtc != null && r.BuildStartedUtc < cutoff)
            .ToListAsync(ct);

        if (stuck.Count == 0)
        {
            return;
        }

        var parkedFailed = new List<int>();
        foreach (var r in stuck)
        {
            if (r.BuildAttempts >= engine.MaxAttempts)
            {
                var parkError = $"build exceeded {engine.MaxAttempts} attempts and was parked as Failed";
                r.Status = CoinRequestStatus.Failed;
                r.LastBuildError = parkError;
                r.BuildFinishedUtc = DateTime.UtcNow;
                // Per-attempt history: record the parked-failed attempt. No live StringBuilder here, so
                // seed the run log from the latest snapshot plus the park note (additive to the snapshot).
                var parkLog = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(r.BuildLog))
                {
                    parkLog.AppendLine(r.BuildLog);
                }
                parkLog.AppendLine("PARKED: " + parkError);
                RecordRun(r, CoinRequestStatus.Failed, parkLog, parkError);
                parkedFailed.Add(r.Id);
                logger.LogWarning("Request {RequestId} parked Failed after {Attempts} attempts", r.Id, r.BuildAttempts);
                notifications.OpsError(SlackChannelKind.Forge, $"req-{r.Id} ({r.Ticker}) PARKED Failed after {r.BuildAttempts} attempts: {parkError}");
            }
            else
            {
                r.Status = CoinRequestStatus.Queued;
                logger.LogWarning("Reclaimed stuck request {RequestId} back to Queued (was Building since {Started:O})",
                    r.Id, r.BuildStartedUtc);
            }
        }

        await db.SaveChangesAsync(ct);

        // Apply the same Failed-build compensation (token refund + free retry) to parked builds,
        // and release the Internal scheduler slot they were holding (parked = terminal Failed).
        foreach (var id in parkedFailed)
        {
            await CompensateIfFailedAsync(id, ct);
            await ReleaseInternalSlotAsync(id, ct);
        }
    }

    private async Task MaybeDailySweepAsync(CancellationToken ct)
    {
        if (!engineOptions.CurrentValue.DailySweep)
        {
            return;
        }
        if (DateTime.UtcNow - _lastSweepUtc < TimeSpan.FromDays(1))
        {
            return;
        }
        _lastSweepUtc = DateTime.UtcNow;

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var queued = await db.CoinRequests.CountAsync(r => r.Status == CoinRequestStatus.Queued, ct);
        var building = await db.CoinRequests.CountAsync(r => r.Status == CoinRequestStatus.Building, ct);
        var ready = await db.CoinRequests.CountAsync(r => r.Status == CoinRequestStatus.Ready, ct);
        var failed = await db.CoinRequests.CountAsync(r => r.Status == CoinRequestStatus.Failed, ct);
        logger.LogInformation("Daily build queue health  -  Queued {Queued}, Building {Building}, Ready {Ready}, Failed {Failed}",
            queued, building, ready, failed);
        notifications.OpsInfo(SlackChannelKind.Server,
            $":clipboard: daily build queue health  -  queued={queued} . building={building} . ready={ready} . failed={failed}");
    }

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    // Keep both head (recipe/setup) AND tail (the terminal error)  -  60k head-only dropped the failure line.
    private static string Truncate(string s, int max = 4_000_000)
    {
        if (s.Length <= max) return s;
        var head = max * 2 / 5;
        return s[..head] + $"\n...(truncated {s.Length - max:N0} chars)...\n" + s[^(max - head)..];
    }

    private void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not delete work tree {Dir}", dir);
        }
    }
}
