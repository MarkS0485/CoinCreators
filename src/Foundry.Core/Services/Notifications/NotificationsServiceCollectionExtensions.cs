using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Slack;

namespace Foundry.Core.Services.Notifications;

/// <summary>
/// Registers the Discord + Slack notification stack as one unit. Mirrors the existing service-seam
/// conventions: <c>Configure&lt;TOptions&gt;</c> binding, named <c>HttpClient</c>s with a timeout + User-Agent,
/// singleton clients (they only use the factory + options), a singleton dispatcher fan-in, and hosted
/// services for the drain writer and the one-shot Slack channel initializer.
///
/// Everything is SAFE to register unconditionally: with <c>Discord:Enabled</c> / <c>Slack:Enabled</c> false
/// (the defaults) the clients make no HTTP calls, the writer drains-and-discards, and the initializer is a
/// no-op  -  so the app behaves exactly as before until an operator turns each on.
/// </summary>
public static class NotificationsServiceCollectionExtensions
{
    public static IServiceCollection AddNotifications(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<DiscordOptions>(config.GetSection(DiscordOptions.SectionName));
        services.Configure<SlackOptions>(config.GetSection(SlackOptions.SectionName));
        services.Configure<NotificationOptions>(config.GetSection(NotificationOptions.SectionName));

        services.AddHttpClient(DiscordRestClient.HttpClientName, http =>
        {
            http.Timeout = TimeSpan.FromSeconds(15);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Foundry.Core/1.0 (+https://foundry; notifications)");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });
        services.AddHttpClient(SlackClient.HttpClientName, http =>
        {
            http.Timeout = TimeSpan.FromSeconds(15);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Foundry.Core/1.0 (+https://foundry; notifications)");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });

        services.AddSingleton<IDiscordClient, DiscordRestClient>();
        services.AddSingleton<IDiscordOAuthService, DiscordOAuthService>();
        services.AddSingleton<DiscordOpsChannels>();
        services.AddSingleton<DiscordInvite>();
        // Per-order role/channel provisioning shared by the writer + the OAuth callback (stateless; uses
        // the client + the per-call AppDbContext, so a singleton is safe).
        services.AddSingleton<DiscordOrderProvisioner>();
        services.AddSingleton<ISlackClient, SlackClient>();
        services.AddSingleton<ISlackNotifier, SlackNotifier>();

        services.AddSingleton<NotificationDispatcher>();
        services.AddHostedService<NotificationWriter>();
        services.AddHostedService<SlackChannelInitializer>();
        services.AddHostedService<SlackHeartbeat>();
        services.AddHostedService<DiscordChannelInitializer>();

        return services;
    }
}
