using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Services;

/// <summary>
/// Lightweight hosted service that reconciles request status against the build-output
/// folder. It periodically scans for artifacts/failure markers and flips rows that are
/// <see cref="CoinRequestStatus.Queued"/> or <see cref="CoinRequestStatus.Building"/> to
/// <see cref="CoinRequestStatus.Ready"/> or <see cref="CoinRequestStatus.Failed"/>,
/// recording <see cref="BuildArtifact"/> rows with a 90-day window for the demo tier.
/// </summary>
public sealed class BuildStatusPoller(
    IServiceScopeFactory scopeFactory,
    IBuildHandoff handoff,
    ILogger<BuildStatusPoller> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DemoArtifactLifetime = TimeSpan.FromDays(90);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await ReconcileAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Build status reconciliation failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ReconcileAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var pending = await db.CoinRequests
            .Where(r => r.Status == CoinRequestStatus.Queued || r.Status == CoinRequestStatus.Building)
            .ToListAsync(ct);

        foreach (var request in pending)
        {
            if (handoff.HasFailureMarker(request.Id))
            {
                request.Status = CoinRequestStatus.Failed;
                logger.LogInformation("Request {RequestId} marked Failed", request.Id);
                continue;
            }

            var discovered = handoff.DiscoverArtifacts(request.Id);
            if (discovered.Count == 0)
            {
                // Output folder seen but empty (or absent) → engine has picked it up / is working.
                if (request.Status == CoinRequestStatus.Queued)
                {
                    request.Status = CoinRequestStatus.Building;
                }
                continue;
            }

            var existing = await db.BuildArtifacts
                .Where(a => a.CoinRequestId == request.Id)
                .Select(a => a.RelativePath)
                .ToListAsync(ct);

            foreach (var artifact in discovered)
            {
                if (existing.Contains(artifact.RelativePath))
                {
                    continue;
                }

                db.BuildArtifacts.Add(new BuildArtifact
                {
                    CoinRequestId = request.Id,
                    FileName = artifact.FileName,
                    RelativePath = artifact.RelativePath,
                    SizeBytes = artifact.SizeBytes,
                    CreatedUtc = DateTime.UtcNow,
                    ExpiresUtc = request.Tier == CoinTier.Demo
                        ? DateTime.UtcNow.Add(DemoArtifactLifetime)
                        : null,
                });
            }

            request.Status = CoinRequestStatus.Ready;
            logger.LogInformation("Request {RequestId} marked Ready ({Count} artifact(s))", request.Id, discovered.Count);
        }

        await db.SaveChangesAsync(ct);
    }
}
