using Foundry.Core.Areas.Admin.Services;
using Foundry.Core.Services.Settings;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Primitives;

namespace Foundry.Core.Services.Setup;

/// <summary>
/// Default <see cref="ISetupStateService"/>. Singleton so the hard gate's hot path is a cached boolean read:
/// the complete-state is cached in <see cref="_complete"/> and only recomputed when it is not yet known to be
/// true. The cache is invalidated on every settings write via <see cref="ChangeToken.OnChange"/> over
/// <see cref="SettingsService.GetChangeToken"/>, so an operator edit that satisfies the required set (or the
/// wizard writing <c>Setup:Complete</c>) flips the gate open without a restart.
///
/// All DB work runs in a fresh scope (the SettingsService / UserManager / ReadinessChecks are scoped).
/// </summary>
public sealed class SetupStateService : ISetupStateService, IDisposable
{
    /// <summary>The DB-backed flag short-circuiting every later check once first-run setup is done.</summary>
    public const string CompleteKey = "Setup:Complete";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SetupStateService> _logger;
    private readonly IDisposable? _changeRegistration;

    // Tri-state cache (a bool? cannot be volatile): 0 = unknown/recompute, 1 = sealed complete (sticky),
    // 2 = computed-incomplete. Read/written via Volatile so the change-token reset is seen across threads.
    private const int StateUnknown = 0, StateComplete = 1, StateIncomplete = 2;
    private int _state = StateUnknown;

    public SetupStateService(IServiceScopeFactory scopeFactory, ILogger<SetupStateService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;

        // Any settings write trips the token: drop the cached state so the next check recomputes against the
        // fresh values. Re-subscribes itself each fire (OnChange re-registers via the producer delegate).
        _changeRegistration = ChangeToken.OnChange(
            () =>
            {
                using var scope = _scopeFactory.CreateScope();
                return scope.ServiceProvider.GetRequiredService<SettingsService>().GetChangeToken();
            },
            () => Volatile.Write(ref _state, StateUnknown));
    }

    public async Task<bool> IsCompleteAsync(CancellationToken ct = default)
    {
        // Hot path: already known complete (sticky)  -  no DB hit.
        if (Volatile.Read(ref _state) == StateComplete)
        {
            return true;
        }

        using var scope = _scopeFactory.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();

        // Fast path: the persisted flag. Once set, complete forever.
        if (settings.GetBool(CompleteKey))
        {
            Volatile.Write(ref _state, StateComplete);
            return true;
        }

        // Otherwise compute: the required readiness set AND at least one Admin account.
        var readiness = scope.ServiceProvider.GetRequiredService<IReadinessChecks>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();

        var report = await readiness.EvaluateAsync(ct);
        var admins = await userManager.GetUsersInRoleAsync(AdminOptions.RoleName);
        var done = report.RequiredMet && admins.Count > 0;

        if (done)
        {
            // Auto-seal: a fully config/env-seeded estate (no wizard run) still unlocks the site.
            await settings.SetAsync(CompleteKey, "true", isSecret: false, userId: null, ct);
            Volatile.Write(ref _state, StateComplete);
            return true;
        }

        Volatile.Write(ref _state, StateIncomplete);
        return false;
    }

    public async Task MarkCompleteAsync(string? userId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();
        await settings.SetAsync(CompleteKey, "true", isSecret: false, userId, ct);
        Volatile.Write(ref _state, StateComplete);
    }

    public async Task<bool> AnyAdminExistsAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var admins = await userManager.GetUsersInRoleAsync(AdminOptions.RoleName);
        return admins.Count > 0;
    }

    public void Dispose() => _changeRegistration?.Dispose();
}
