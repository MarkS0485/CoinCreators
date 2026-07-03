using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Build.Compile;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build;

/// <summary>
/// Post-build step (WS6b): compile the generated coin source into per-platform wallet packages and
/// record each as a <see cref="BuildArtifact"/> alongside the existing source zip. Auto-registered
/// via the IPostBuildStep assembly scan.
///
/// Delegates the actual build to <see cref="WalletCompiler"/> (local cmake/make, or SSH to a build
/// box). RESILIENT + IDEMPOTENT: config-gated (no-op when <c>Compile:Enabled=false</c> or the
/// toolchain/box is unavailable), and it skips any platform whose <see cref="BuildArtifact"/> already
/// exists for this request (so a retry/re-run never duplicates rows). Never throws out of the build
/// loop. Paid coins keep their downloads forever; Demo packages inherit the request's 90-day window.
/// </summary>
public sealed class CompileStep(
    AppDbContext db,
    WalletCompiler compiler,
    IOptionsMonitor<CompileOptions> options,
    NotificationDispatcher notifications,
    ILogger<CompileStep> logger) : IPostBuildStep
{
    private static readonly TimeSpan DemoArtifactLifetime = TimeSpan.FromDays(90);

    public async Task RunAsync(PostBuildContext context, CancellationToken ct)
    {
        if (!options.CurrentValue.Enabled)
        {
            context.Log.AppendLine("Compile: wallet compilation disabled  -  skipped.");
            return;
        }

        var request = context.Request;

        // Existing per-platform packages for this request (idempotency guard against re-runs).
        var existing = await db.BuildArtifacts
            .Where(a => a.CoinRequestId == request.Id)
            .Select(a => a.FileName)
            .ToListAsync(ct);
        var existingSet = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<CompiledArtifact> produced;
        try
        {
            // Use the lane (box) the BuildWorker assigned this build to, when running the parallel pool;
            // otherwise the shared top-level options (single-box legacy behaviour).
            var lane = context.CompileLane;
            produced = lane is not null
                ? await compiler.CompileAsync(lane, context.SourceDir, context.ArtifactDir, context.BinaryName, context.Log, ct)
                : await compiler.CompileAsync(context.SourceDir, context.ArtifactDir, context.BinaryName, context.Log, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Defence in depth  -  the compiler degrades gracefully, but never let compilation fail delivery.
            logger.LogError(ex, "Wallet compilation threw for request {RequestId}", request.Id);
            notifications.OpsError(SlackChannelKind.Forge, $"Wallet compilation threw for request {request.Id}", ex);
            context.Log.AppendLine($"Compile: error (non-fatal): {ex.Message}");
            return;
        }

        if (produced.Count == 0)
        {
            context.Log.AppendLine("Compile: no wallet packages produced (see log above for why).");
            return;
        }

        var outputRoot = context.OutputRoot;
        var added = 0;
        foreach (var art in produced)
        {
            if (existingSet.Contains(art.FileName))
            {
                // A row for this package already exists (prior run)  -  don't duplicate.
                context.Log.AppendLine($"Compile: artifact row for {art.FileName} already recorded  -  skipped.");
                continue;
            }

            db.BuildArtifacts.Add(new BuildArtifact
            {
                CoinRequestId = request.Id,
                FileName = art.FileName,
                RelativePath = Path.GetRelativePath(outputRoot, art.FullPath).Replace('\\', '/'),
                SizeBytes = art.SizeBytes,
                CreatedUtc = DateTime.UtcNow,
                // Match the source-zip policy: Demo downloads expire after 90 days, paid never.
                ExpiresUtc = request.Tier == CoinTier.Demo ? DateTime.UtcNow.Add(DemoArtifactLifetime) : null,
            });
            existingSet.Add(art.FileName);
            added++;

            // Per-platform stage report (genesis/source already reported by the BuildWorker).
            var platformLabel = art.Platform switch
            {
                "linux" => " Linux",
                "windows" => " Windows",
                "macos" => " macOS",
                _ => art.Platform,
            };
            notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildProgress,
                $"{platformLabel} wallet compiled for **{request.Name}** ({request.Ticker})  -  {art.SizeBytes / 1048576} MB.");
        }

        if (added > 0)
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation(
                "Recorded {Count} compiled wallet package(s) for request {RequestId}", added, request.Id);
        }
    }
}
