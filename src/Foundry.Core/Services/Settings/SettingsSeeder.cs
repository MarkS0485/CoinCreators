using Foundry.Core.Data;
using Foundry.Core.Models.Settings;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Services.Settings;

/// <summary>
/// One-time, idempotent seed of the <c>AppSetting</c> table from the committed factory-default seed files
/// (<c>seed-data/settings.json</c> + the Development override). Runs in the startup scope right after
/// <c>db.Database.Migrate()</c> and BEFORE anything eagerly binds options (the payment pools, the background
/// workers), so the seeded values are in the configuration overlay before any consumer reads them. For each
/// seed key ABSENT from the table it inserts the value; keys already present are left untouched  -  the DB is
/// authoritative once seeded, so re-running on a later boot never clobbers operator edits.
///
/// The seed files carry NO secrets: SMTP token, PATs, API keys and the artifact signing key resolve from env
/// vars (or, in dev, <c>App_Data/dev-secrets.json</c> via <see cref="Foundry.Core.Services.Startup.DevConfigSeeder"/>),
/// never from committed source  -  so everything seeded here is non-secret.
/// </summary>
public static class SettingsSeeder
{
    /// <summary>
    /// Seed the absent factory-default settings, then reload the overlay so the just-seeded values flow into
    /// <see cref="IConfiguration"/> and every options consumer (incl. the eagerly-built ones) sees them.
    /// Never throws  -  a failure logs and the app falls back to options-class defaults.
    /// </summary>
    public static async Task ApplySeedAsync(
        AppDbContext db,
        IHostEnvironment env,
        AppSettingsConfigurationSource configSource,
        ILogger logger,
        CancellationToken ct = default)
    {
        try
        {
            var present = (await db.Set<AppSetting>().Select(s => s.Key).ToListAsync(ct))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var seed = SeedDataFile.LoadFlattened(env.ContentRootPath, env.EnvironmentName, logger);

            var inserted = 0;
            foreach (var (key, value) in seed)
            {
                if (present.Contains(key) || string.IsNullOrEmpty(value))
                {
                    continue;
                }

                db.Set<AppSetting>().Add(new AppSetting
                {
                    Key = key,
                    Value = value,
                    IsSecret = false, // the seed files never carry secrets
                    UpdatedUtc = DateTime.UtcNow,
                    UpdatedByUserId = null, // seeded from the committed defaults, not an admin
                });
                inserted++;
            }

            if (inserted > 0)
            {
                await db.SaveChangesAsync(ct);
                logger.LogInformation("Settings seeder inserted {Count} setting(s) from seed-data.", inserted);

                // The AppSettingsConfigurationProvider loaded during the config build (empty on a fresh DB).
                // Reload it now so the just-seeded values flow into IConfiguration and every IOptions(Monitor)
                // binds them  -  including the eagerly-constructed payment pools later in startup.
                configSource.Provider?.ReloadNow();
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Settings seeding failed; the site will start and fall back to options-class defaults.");
        }
    }
}
