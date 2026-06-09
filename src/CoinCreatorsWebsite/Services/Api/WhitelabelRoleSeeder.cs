using CoinCreatorsWebsite.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Services.Api;

/// <summary>
/// Startup seeder that ensures the <c>Whitelabel</c> role exists and reconciles it onto every user
/// with an ACTIVE <see cref="Models.WhiteLabel.Reseller"/> (and removes it from inactive ones), so
/// the cookie principal's role survives data restores / role drift. Idempotent; never throws out of
/// the host. Mirrors <c>AdminSeeder</c>.
/// </summary>
public sealed class WhitelabelRoleSeeder(
    IServiceScopeFactory scopeFactory,
    ILogger<WhitelabelRoleSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            if (!await roleManager.RoleExistsAsync(ResellerService.Role))
            {
                await roleManager.CreateAsync(new IdentityRole(ResellerService.Role));
            }

            var resellers = await db.Resellers.Select(r => new { r.OwnerUserId, r.Active }).ToListAsync(cancellationToken);
            foreach (var r in resellers)
            {
                var user = await userManager.FindByIdAsync(r.OwnerUserId);
                if (user is null)
                {
                    continue;
                }
                var inRole = await userManager.IsInRoleAsync(user, ResellerService.Role);
                if (r.Active && !inRole)
                {
                    await userManager.AddToRoleAsync(user, ResellerService.Role);
                }
                else if (!r.Active && inRole)
                {
                    await userManager.RemoveFromRoleAsync(user, ResellerService.Role);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Whitelabel role seeding failed; the site will start without reconciled reseller roles.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
