using Microsoft.AspNetCore.Identity;

namespace Foundry.Core.Areas.Admin.Services;

/// <summary>
/// DEV-ONLY convenience seeder. Creates a confirmed admin account so the console can be
/// driven locally (e.g. for screenshots/QA) without a manual registration round-trip.
/// Strictly gated: runs ONLY when the environment is Development AND the flag
/// <c>SeedDevAdmin</c> (config key or env var <c>SEED_DEV_ADMIN</c>) is true. Never runs in
/// Production, and never throws out of the host. Idempotent. Remove the flag before go-live.
/// Credentials come from <c>DevAdmin:Email</c>/<c>DevAdmin:Password</c> (sensible dev defaults).
/// </summary>
public sealed class DevAdminSeeder(
    IServiceScopeFactory scopeFactory,
    IConfiguration config,
    IHostEnvironment env,
    ILogger<DevAdminSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var enabled = config.GetValue<bool>("SeedDevAdmin")
            || string.Equals(Environment.GetEnvironmentVariable("SEED_DEV_ADMIN"), "true", StringComparison.OrdinalIgnoreCase);
        if (!env.IsDevelopment() || !enabled)
        {
            return;
        }

        var email = config["DevAdmin:Email"]?.Trim();
        if (string.IsNullOrWhiteSpace(email)) email = "admin@foundry.local";
        var password = config["DevAdmin:Password"];
        if (string.IsNullOrWhiteSpace(password)) password = "DevAdmin!2026";

        try
        {
            using var scope = scopeFactory.CreateScope();
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();

            if (!await roleManager.RoleExistsAsync(AdminOptions.RoleName))
            {
                await roleManager.CreateAsync(new IdentityRole(AdminOptions.RoleName));
            }

            var user = await userManager.FindByEmailAsync(email);
            if (user is null)
            {
                user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
                var created = await userManager.CreateAsync(user, password);
                if (!created.Succeeded)
                {
                    logger.LogWarning("DEV admin seed failed for {Email}: {Errors}",
                        email, string.Join("; ", created.Errors.Select(e => e.Description)));
                    return;
                }
            }

            if (!await userManager.IsInRoleAsync(user, AdminOptions.RoleName))
            {
                await userManager.AddToRoleAsync(user, AdminOptions.RoleName);
            }

            logger.LogWarning("DEV admin available: {Email} (Development + SeedDevAdmin flag). REMOVE before go-live.", email);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "DEV admin seeding skipped due to error.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
