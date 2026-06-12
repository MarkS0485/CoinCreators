using System.Text.Json;
using Foundry.Core.Services.Settings;

namespace Foundry.Core.Services.Startup;

/// <summary>
/// DEVELOPMENT-ONLY config seeder: makes a local dev box fully configured against the new DB-backed
/// settings model so the operator never has to walk the first-run wizard on every fresh DB. It runs only
/// in <see cref="IHostEnvironment.IsDevelopment"/> and is idempotent (it only writes keys that are ABSENT
/// from the DB, so it never clobbers an operator edit or a wizard entry).
///
/// What it seeds:
///   • the operator SECRETS — read from the env vars already set on this box (the same names the options
///     classes carry) and, for any key present in the gitignored <c>App_Data/dev-secrets.json</c>, from
///     there first (that file is how the GitHub frontend PAT is supplied without ever entering committed
///     source). Each secret is stored ENCRYPTED via <see cref="SettingsService.SetAsync"/> (DataProtection),
///     exactly the env→DB migration the production wizard performs;
///   • a few non-secret operator values (Business identity, Admin allowlist) from the effective config, so
///     <c>/Admin/Settings</c> shows real DB-backed values;
///   • <c>Setup:Complete=true</c>, so the first-run hard gate is satisfied on a dev box.
///
/// SECURITY: this class contains NO secret values. It only ever READS env vars / the gitignored dev-secrets
/// file and writes ciphertext into the local <c>foundry.db</c>. Nothing here is committed.
/// </summary>
public sealed class DevConfigSeeder(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IHostEnvironment env,
    ILogger<DevConfigSeeder> logger) : IHostedService
{
    /// <summary>DB secret key → the env var that carries its value on a dev box (matches the options classes).</summary>
    private static readonly (string DbKey, string EnvVar)[] Secrets =
    [
        ("GitHub:Token",        "GH_TOKEN"),
        ("Discord:BotToken",    "DISCORD_BOT_TOKEN"),
        ("Discord:ClientSecret","DISCORD_CLIENT_SECRET"),
        ("Slack:Token",         "SLACK_TOKEN"),
        ("Hyperstack:ApiKey",   "HYPERSTACK_API_KEY"),
        ("Artifacts:SigningKey","FORGE_ARTIFACT_SIGNING_KEY"),
    ];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Hard guard: never in Production, and opt-outable via SeedDevConfig=false / SEED_DEV_CONFIG=false.
        if (!env.IsDevelopment())
        {
            return;
        }
        var flag = configuration["SeedDevConfig"] ?? Environment.GetEnvironmentVariable("SEED_DEV_CONFIG");
        if (string.Equals(flag, "false", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();

            var devSecrets = LoadDevSecretsFile();
            var seeded = 0;

            // --- Secrets: dev-secrets.json override, else the env var; encrypted at rest; absent-only. ---
            foreach (var (dbKey, envVar) in Secrets)
            {
                if (settings.HasDbValue(dbKey))
                {
                    continue;
                }
                var value = devSecrets.GetValueOrDefault(dbKey) ?? Environment.GetEnvironmentVariable(envVar);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }
                await settings.SetAsync(dbKey, value, isSecret: true, "dev-config-seeder", cancellationToken);
                seeded++;
                logger.LogInformation("Dev config: seeded secret {Key} (encrypted) from {Source}.",
                    dbKey, devSecrets.ContainsKey(dbKey) ? "dev-secrets.json" : envVar);
            }

            // --- A few non-secret operator values from effective config, so the Settings page is populated. ---
            await SeedIfAbsent(settings, "Business:Name", configuration["Business:Name"], cancellationToken, () => seeded++);
            await SeedIfAbsent(settings, "Business:Email", configuration["Business:Email"], cancellationToken, () => seeded++);
            await SeedIfAbsent(settings, "Business:Url", configuration["Business:Url"], cancellationToken, () => seeded++);
            await SeedIfAbsent(settings, "Business:Tagline", configuration["Business:Tagline"], cancellationToken, () => seeded++);

            var adminEmails = configuration.GetSection("Admin:Emails").Get<string[]>() ?? [];
            if (adminEmails.Length > 0)
            {
                await SeedIfAbsent(settings, "Admin:Emails", string.Join('\n', adminEmails), cancellationToken, () => seeded++);
            }

            // --- Satisfy the first-run gate on a dev box. ---
            if (!settings.GetBool("Setup:Complete"))
            {
                await settings.SetAsync("Setup:Complete", "true", isSecret: false, "dev-config-seeder", cancellationToken);
                seeded++;
            }

            if (seeded > 0)
            {
                logger.LogInformation("Dev config seeder wrote {Count} setting(s) into the dev DB (idempotent; absent-only).", seeded);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Dev config seeding failed; the dev box will fall back to config/env values.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static async Task SeedIfAbsent(
        SettingsService settings, string key, string? value, CancellationToken ct, Action onSeeded)
    {
        if (string.IsNullOrWhiteSpace(value) || settings.HasDbValue(key))
        {
            return;
        }
        await settings.SetAsync(key, value, isSecret: false, "dev-config-seeder", ct);
        onSeeded();
    }

    /// <summary>
    /// Reads <c>App_Data/dev-secrets.json</c> (a gitignored flat object of <c>"DbKey": "value"</c>) if it
    /// exists. This is the only channel a real secret value (e.g. the GitHub frontend PAT) enters from —
    /// never committed source. Missing file / bad JSON → empty map (env vars then supply the secrets).
    /// </summary>
    private Dictionary<string, string> LoadDevSecretsFile()
    {
        try
        {
            var path = Path.Combine(env.ContentRootPath, "App_Data", "dev-secrets.json");
            if (!File.Exists(path))
            {
                return new(StringComparer.OrdinalIgnoreCase);
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.StartsWith('_'))
                {
                    continue; // comment keys
                }
                if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { Length: > 0 } v)
                {
                    map[prop.Name] = v;
                }
            }
            return map;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read App_Data/dev-secrets.json; falling back to env vars for dev secrets.");
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }
}
