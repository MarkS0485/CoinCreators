using Foundry.Core.Data;
using Foundry.Core.Models.Settings;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Services.Settings;

/// <summary>
/// One-time, idempotent seed of the <c>AppSetting</c> table from config/env, mirroring the
/// <see cref="Foundry.Core.Areas.Admin.Services.AdminSeeder"/> pattern (hosted service, fresh scope,
/// runs after <c>db.Database.Migrate()</c>). For each known seed key that is ABSENT from the table it
/// inserts the current config/env value (protecting secrets). Keys already present are left untouched —
/// the DB is authoritative once seeded, so re-running on a later boot never clobbers operator edits.
///
/// Deliberately does NOT seed <c>GitHub:Token</c>: the live GH_TOKEN stays env-resolved unless the
/// operator sets an encrypted override from the Settings UI.
/// </summary>
public sealed class SettingsSeeder(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    AppSettingsConfigurationSource configSource,
    NotificationDispatcher notifications,
    ILogger<SettingsSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var protector = scope.ServiceProvider.GetRequiredService<SettingsSecretProtector>();

            var existing = await db.Set<AppSetting>()
                .Select(s => s.Key)
                .ToListAsync(cancellationToken);
            var present = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var inserted = 0;
            foreach (var key in SettingsCatalog.SeedKeys)
            {
                if (present.Contains(key))
                {
                    continue;
                }

                var raw = configuration[key] ?? Environment.GetEnvironmentVariable(key.Replace(":", "__"));
                if (string.IsNullOrEmpty(raw))
                {
                    // Nothing to seed for this key yet; the UI/overlay falls back to config/env at read time.
                    continue;
                }

                var isSecret = SettingsCatalog.IsSecretKey(key);
                db.Set<AppSetting>().Add(new AppSetting
                {
                    Key = key,
                    Value = isSecret ? protector.Protect(raw) : raw,
                    IsSecret = isSecret,
                    UpdatedUtc = DateTime.UtcNow,
                    UpdatedByUserId = null, // seeded from config, not an admin
                });
                inserted++;
            }

            if (inserted > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Settings seeder inserted {Count} setting(s) from config/env.", inserted);

                // On a fresh DB the AppSettingsConfigurationProvider loaded EMPTY (it ran during the config
                // build, before the table was seeded). Reload it now so the just-seeded non-secret values
                // flow into IConfiguration and every IOptionsMonitor picks them up without a restart.
                configSource.Provider?.ReloadNow();
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Settings seeding failed; the site will start and fall back to config/env values.");
            notifications.OpsError(SlackChannelKind.Stack, "Settings seeding failed", ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
