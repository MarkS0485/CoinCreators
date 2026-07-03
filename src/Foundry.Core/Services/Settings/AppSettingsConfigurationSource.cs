namespace Foundry.Core.Services.Settings;

using Microsoft.Extensions.Configuration;

/// <summary>
/// An <see cref="IConfigurationSource"/> that surfaces the NON-SECRET rows of the <c>AppSettings</c> table
/// into <see cref="IConfiguration"/>, so an operator's runtime edits override the committed appsettings/env
/// for EVERY bound options type  -  not just the handful that had a bespoke DB overlay.
///
/// Added LAST to <c>builder.Configuration</c> so it wins over appsettings + env at bind time. It runs during
/// the configuration build (before DI exists), so the provider opens its OWN SQLite connection from the
/// connection string. Secrets are deliberately EXCLUDED here (<c>IsSecret = 1</c>): those resolve through
/// <see cref="ISecretResolver"/> (DB-encrypted-first -> env), never via plaintext config.
///
/// The single built <see cref="AppSettingsConfigurationProvider"/> instance is captured in <see cref="Provider"/>
/// after <see cref="Build"/> runs, so the seeder (post-seed) and the change-token binder (post-edit) can call
/// <see cref="AppSettingsConfigurationProvider.ReloadNow"/> on the SAME instance.
/// </summary>
public sealed class AppSettingsConfigurationSource(string connectionString) : IConfigurationSource
{
    /// <summary>The SQLite connection string the provider opens its own connection from.</summary>
    public string ConnectionString { get; } = connectionString;

    /// <summary>
    /// The built provider instance, set once <see cref="Build"/> has run during the configuration build.
    /// Lets the seeder / change-token binder reload the SAME instance (rather than building a fresh one).
    /// </summary>
    public AppSettingsConfigurationProvider? Provider { get; private set; }

    public IConfigurationProvider Build(IConfigurationBuilder builder)
    {
        var provider = new AppSettingsConfigurationProvider(ConnectionString);
        Provider = provider;
        return provider;
    }
}
