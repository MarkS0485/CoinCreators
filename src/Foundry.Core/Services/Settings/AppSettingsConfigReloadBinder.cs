namespace Foundry.Core.Services.Settings;

using Microsoft.Extensions.Primitives;

/// <summary>
/// Keeps the <see cref="AppSettingsConfigurationProvider"/> in sync with operator edits: subscribes to the
/// <see cref="SettingsService"/> change token (which fires on EVERY settings write) and reloads the provider
/// so the new DB values flow into <see cref="IConfiguration"/>  -  and thus into every <c>IOptionsMonitor</c>
/// re-bind  -  with no restart.
///
/// CAPTIVE-DEPENDENCY NOTE: <see cref="SettingsService"/> is scoped (it uses the DbContext) and this is a
/// singleton hosted service, so the change-token factory resolves a FRESH scope each time
/// <see cref="ChangeToken.OnChange{TState}"/> re-subscribes  -  never holding the scoped service.
/// </summary>
public sealed class AppSettingsConfigReloadBinder(
    AppSettingsConfigurationSource source,
    IServiceScopeFactory scopeFactory) : IHostedService
{
    private IDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // ChangeToken.OnChange re-acquires a fresh single-shot token after each fire, so it keeps tracking
        // writes for the life of the process. A fresh scope per call avoids capturing the scoped SettingsService.
        _subscription = ChangeToken.OnChange(
            () =>
            {
                using var scope = scopeFactory.CreateScope();
                return scope.ServiceProvider.GetRequiredService<SettingsService>().GetChangeToken();
            },
            () => source.Provider?.ReloadNow());

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }
}
