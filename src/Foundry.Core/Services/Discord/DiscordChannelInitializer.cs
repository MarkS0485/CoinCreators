using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Discord;

/// <summary>
/// One-shot hosted service that gives Discord parity with Slack at startup: when Discord is enabled and
/// <see cref="DiscordOptions.OpsChannelsEnabled"/> is set, it find-or-creates a STANDING channel for each
/// <see cref="SlackChannelKind"/> (mirroring the Slack ops channel names), records their ids in
/// <see cref="DiscordOpsChannels"/> so the writer can route the errors-only firehose into them, and posts a
/// boot banner to the server channel. No-op when disabled. Best-effort: every failure is logged (and the
/// guild-level failure is surfaced to Slack #systems-monitor) but never stops the app booting.
/// </summary>
public sealed class DiscordChannelInitializer : BackgroundService
{
    private readonly IDiscordClient _discord;
    private readonly DiscordOpsChannels _opsChannels;
    private readonly DiscordInvite _invite;
    private readonly IOptionsMonitor<DiscordOptions> _discordOptions;
    private readonly IOptionsMonitor<SlackOptions> _slackOptions;
    private readonly Notifications.NotificationDispatcher _dispatcher;
    private readonly IHostEnvironment _env;
    private readonly ILogger<DiscordChannelInitializer> _log;

    public DiscordChannelInitializer(
        IDiscordClient discord,
        DiscordOpsChannels opsChannels,
        DiscordInvite invite,
        IOptionsMonitor<DiscordOptions> discordOptions,
        IOptionsMonitor<SlackOptions> slackOptions,
        Notifications.NotificationDispatcher dispatcher,
        IHostEnvironment env,
        ILogger<DiscordChannelInitializer> log)
    {
        _discord = discord;
        _opsChannels = opsChannels;
        _invite = invite;
        _discordOptions = discordOptions;
        _slackOptions = slackOptions;
        _dispatcher = dispatcher;
        _env = env;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = _discordOptions.CurrentValue;
        // The ops-channel mirror is gated on OpsChannelsEnabled, but the permanent invite (Task 5) is an
        // independent feature, so we run when Discord is enabled even if ops channels are off.
        if (!_discord.Enabled)
            return;

        try
        {
            if (opts.OpsChannelsEnabled)
            {
                var slack = _slackOptions.CurrentValue;
                foreach (var (kind, _) in slack.Routes())
                {
                    var name = slack.ChannelFor(kind);
                    var id = await _discord.EnsureStandingChannelAsync(name, stoppingToken);
                    if (id is not null)
                    {
                        _opsChannels.Set(kind, id);
                        _log.LogInformation("Discord: standing ops channel ready  -  {Kind} -> #{Name} ({Id}).", kind, name, id);
                    }
                    else
                    {
                        _log.LogWarning("Discord: could not ensure standing ops channel {Kind} (#{Name}).", kind, name);
                    }
                }

                // Boot banner to the server channel (posted directly, like the Slack heartbeat  -  not gated).
                var serverId = _opsChannels.Get(SlackChannelKind.Server);
                if (serverId is not null)
                {
                    var banner =
                        $":wave: **Foundry.Core is up**  -  env=`{_env.EnvironmentName}` . host=`{Environment.MachineName}` . "
                        + $"{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC. Errors and key milestones will post to the relevant channels.";
                    await _discord.PostMessageAsync(serverId, banner, stoppingToken);
                }
            }

            // Permanent server-invite (Task 5): use the configured InviteChannelId, else fall back to the
            // resolved server ops channel; if neither is available, skip gracefully (views hide the link).
            await ResolveInviteAsync(opts, stoppingToken);
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Discord: standing-channel initialization failed at startup; ops mirror will be best-effort.");
            _dispatcher.OpsError(SlackChannelKind.Systems, "Discord standing-channel init failed", ex);
        }
    }

    private async Task ResolveInviteAsync(DiscordOptions opts, CancellationToken ct)
    {
        var inviteChannelId = !string.IsNullOrWhiteSpace(opts.InviteChannelId)
            ? opts.InviteChannelId
            : _opsChannels.Get(SlackChannelKind.Server); // fallback to the standing server channel, if any
        if (string.IsNullOrWhiteSpace(inviteChannelId))
        {
            _log.LogInformation("Discord: no InviteChannelId configured and no standing server channel  -  invite link skipped.");
            return;
        }

        var url = await _discord.CreatePermanentInviteAsync(inviteChannelId!, ct);
        if (url is not null)
        {
            _invite.Set(url);
            _log.LogInformation("Discord: permanent server invite ready ({Url}).", url);
        }
        else
        {
            _log.LogWarning("Discord: could not create a permanent server invite (channel {Channel}).", inviteChannelId);
        }
    }
}
