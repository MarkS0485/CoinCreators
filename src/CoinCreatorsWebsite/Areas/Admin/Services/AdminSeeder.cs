using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Areas.Admin.Services;

/// <summary>
/// Startup seeder that (1) ensures the <c>Admin</c> role exists and (2) grants it to any
/// already-registered user whose email appears in <c>Admin:Emails</c>. Runs once at boot,
/// scoped like the other hosted services, and is idempotent: a user added to the allowlist
/// after registering picks up the role on the next startup. New registrations are also
/// reconciled here on the following boot. Never throws out of the host — startup failures
/// in role-seeding must not take the site down.
/// </summary>
public sealed class AdminSeeder(
    IServiceScopeFactory scopeFactory,
    IOptions<AdminOptions> options,
    ILogger<AdminSeeder> logger) : IHostedService
{
    private readonly AdminOptions _opts = options.Value;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();

            // 1) Ensure the role exists.
            if (!await roleManager.RoleExistsAsync(AdminOptions.RoleName))
            {
                var created = await roleManager.CreateAsync(new IdentityRole(AdminOptions.RoleName));
                if (!created.Succeeded)
                {
                    logger.LogError("Could not create {Role} role: {Errors}",
                        AdminOptions.RoleName,
                        string.Join("; ", created.Errors.Select(e => e.Description)));
                    return;
                }
            }

            // 2) Grant the role to every allow-listed user that already exists.
            foreach (var rawEmail in _opts.Emails ?? [])
            {
                var email = rawEmail?.Trim();
                if (string.IsNullOrWhiteSpace(email))
                {
                    continue;
                }

                var user = await userManager.FindByEmailAsync(email);
                if (user is null)
                {
                    logger.LogInformation(
                        "Admin allowlist email {Email} has no registered account yet; will grant on a later startup once they register.",
                        email);
                    continue;
                }

                if (!await userManager.IsInRoleAsync(user, AdminOptions.RoleName))
                {
                    var added = await userManager.AddToRoleAsync(user, AdminOptions.RoleName);
                    if (added.Succeeded)
                    {
                        logger.LogInformation("Granted {Role} role to {Email}", AdminOptions.RoleName, email);
                    }
                    else
                    {
                        logger.LogError("Could not grant {Role} to {Email}: {Errors}",
                            AdminOptions.RoleName, email,
                            string.Join("; ", added.Errors.Select(e => e.Description)));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Admin role seeding failed; the site will start without seeded admins.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
