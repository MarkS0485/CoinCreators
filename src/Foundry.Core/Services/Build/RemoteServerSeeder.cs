using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Services.Build;

/// <summary>
/// Startup seeder that ensures the single, non-deletable Internal build box (the in-app library) exists.
/// Idempotent: creates the row once, then leaves it (an operator may relabel it). The Internal row's
/// capacity is always 1 and execution is owned by the <c>BuildWorker</c>; the scheduler only assigns to
/// it. Never throws out of the host  -  a seeding failure must not take the site down.
/// </summary>
public sealed class RemoteServerSeeder(
    IServiceScopeFactory scopeFactory,
    NotificationDispatcher notifications,
    ILogger<RemoteServerSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var internalRow = await db.RemoteServers
                .FirstOrDefaultAsync(s => s.Kind == RemoteServerKind.Internal, cancellationToken);

            if (internalRow is null)
            {
                var now = DateTime.UtcNow;
                db.RemoteServers.Add(new RemoteServer
                {
                    Name = RemoteServerService.InternalServerName,
                    Kind = RemoteServerKind.Internal,
                    Enabled = true,
                    Status = RemoteServerStatus.Online,
                    // Empty allow-lists on the Internal row mean "all verbs / all bases".
                    AllowedVerbsCsv = string.Empty,
                    AllowedBasesCsv = string.Empty,
                    Cores = 0,
                    RamGb = 0,
                    InFlight = 0,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                });
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Seeded the Internal build box ('{Name}', capacity 1).",
                    RemoteServerService.InternalServerName);
            }
            else if (internalRow.Status != RemoteServerStatus.Online)
            {
                // The in-app library is always available while the host is up.
                internalRow.Status = RemoteServerStatus.Online;
                internalRow.UpdatedUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "RemoteServer seeding failed; the site will start without a seeded Internal box.");
            notifications.OpsError(SlackChannelKind.Stack, "RemoteServer seeding failed", ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
