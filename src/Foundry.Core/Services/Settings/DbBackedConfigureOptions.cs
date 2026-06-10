using System.Collections.Concurrent;
using Foundry.Core.Services.Email;
using Foundry.Core.Services.Github;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Foundry.Core.Services.Settings;

/// <summary>
/// Overlays DB-stored settings onto the bound options AFTER the normal <c>Configure&lt;T&gt;(section)</c>
/// bind, so an operator's runtime edits take effect with no restart. Only keys actually present in the
/// DB are overwritten; everything else keeps its config-file value.
///
/// CAPTIVE-DEPENDENCY NOTE: <see cref="SettingsService"/> is scoped (uses the DbContext) and options
/// configuration runs outside any request scope, so we resolve a FRESH scope per <c>Configure</c> call
/// via <see cref="IServiceScopeFactory"/> — never hold a SettingsService field on these singletons.
/// </summary>
public sealed class EmailSettingsDbOverlay(IServiceScopeFactory scopeFactory)
    : IConfigureOptions<EmailSettings>
{
    public void Configure(EmailSettings options)
    {
        using var scope = scopeFactory.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();

        if (settings.HasDbValue("Email:Host")) options.Host = settings.Get("Email:Host")!;
        if (settings.HasDbValue("Email:Port")) options.Port = settings.GetInt("Email:Port", options.Port);
        if (settings.HasDbValue("Email:FromAddress")) options.FromAddress = settings.Get("Email:FromAddress")!;
        if (settings.HasDbValue("Email:FromName")) options.FromName = settings.Get("Email:FromName")!;
        if (settings.HasDbValue("Email:Username")) options.Username = settings.Get("Email:Username")!;
        if (settings.HasDbValue("Email:Password"))
        {
            var pw = settings.GetSecret("Email:Password");
            if (pw is not null) options.Password = pw;
        }
        if (settings.HasDbValue("Email:UseStartTls")) options.UseStartTls = settings.GetBool("Email:UseStartTls", options.UseStartTls);
    }
}

/// <summary>DB overlay for <see cref="GitHubOptions"/> — mirrors <see cref="EmailSettingsDbOverlay"/>.</summary>
public sealed class GitHubOptionsDbOverlay(IServiceScopeFactory scopeFactory)
    : IConfigureOptions<GitHubOptions>
{
    // The process env value captured the very first time we configure (i.e. the real startup GH_TOKEN),
    // so clearing the DB override can revert to it instead of leaving a stale override until restart.
    private static readonly ConcurrentDictionary<string, string?> OriginalEnv = new();

    public void Configure(GitHubOptions options)
    {
        using var scope = scopeFactory.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();

        if (settings.HasDbValue("GitHub:Enabled")) options.Enabled = settings.GetBool("GitHub:Enabled", options.Enabled);
        if (settings.HasDbValue("GitHub:Org")) options.Org = settings.Get("GitHub:Org")!;
        if (settings.HasDbValue("GitHub:Visibility")) options.Visibility = settings.Get("GitHub:Visibility")!;

        // GitHub:Token is an OPTIONAL encrypted override. Capture the startup env value once, BEFORE any
        // override is applied, so a later "clear" can restore it.
        var envName = options.TokenEnvVar;
        OriginalEnv.GetOrAdd(envName, Environment.GetEnvironmentVariable);

        var token = settings.HasDbValue("GitHub:Token") ? settings.GetSecret("GitHub:Token") : null;
        if (!string.IsNullOrEmpty(token))
        {
            // Set the override so the gh CLI / validator pick it up for this process.
            Environment.SetEnvironmentVariable(envName, token);
        }
        else
        {
            // No (or cleared) override → revert to the original startup token (may be null = unset).
            Environment.SetEnvironmentVariable(envName, OriginalEnv.GetValueOrDefault(envName));
        }
    }
}

/// <summary>
/// Drives <c>IOptionsMonitor&lt;EmailSettings&gt;</c> refresh off the settings change token, so a write
/// via <see cref="SettingsService.SetAsync"/> causes <c>CurrentValue</c> to re-bind (the overlay re-runs).
/// </summary>
public sealed class EmailSettingsChangeTokenSource(IServiceScopeFactory scopeFactory)
    : IOptionsChangeTokenSource<EmailSettings>
{
    public string Name => Microsoft.Extensions.Options.Options.DefaultName;

    public IChangeToken GetChangeToken()
    {
        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetRequiredService<SettingsService>().GetChangeToken();
    }
}

/// <summary>Change-token source for <see cref="GitHubOptions"/> — mirrors the Email one.</summary>
public sealed class GitHubOptionsChangeTokenSource(IServiceScopeFactory scopeFactory)
    : IOptionsChangeTokenSource<GitHubOptions>
{
    public string Name => Microsoft.Extensions.Options.Options.DefaultName;

    public IChangeToken GetChangeToken()
    {
        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetRequiredService<SettingsService>().GetChangeToken();
    }
}
