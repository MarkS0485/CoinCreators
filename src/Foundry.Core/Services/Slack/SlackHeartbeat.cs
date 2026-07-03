using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Slack;

/// <summary>
/// Posts a "server is up" banner to the <see cref="SlackChannelKind.Server"/> channel on startup  -  so an
/// operator can SEE the app came up even when nothing has gone wrong  -  then a recurring status line every
/// <see cref="SlackOptions.HeartbeatIntervalMinutes"/> with live counts. No-op when Slack is disabled.
/// Best-effort: a Slack hiccup never affects the app.
/// </summary>
public sealed class SlackHeartbeat : BackgroundService
{
    private readonly ISlackNotifier _slack;
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptionsMonitor<SlackOptions> _slackOptions;
    private readonly IOptionsMonitor<DiscordOptions> _discordOptions;
    private readonly ISecretResolver _secrets;
    private readonly IHostEnvironment _env;
    private readonly Foundry.Core.Services.Diagnostics.IWorkerHeartbeatRegistry _heartbeats;
    private readonly ILogger<SlackHeartbeat> _log;

    /// <summary>The worker name reported to the heartbeat registry (admin "Worker health" board).</summary>
    private const string HeartbeatName = "SlackHeartbeat";

    public SlackHeartbeat(
        ISlackNotifier slack,
        IServiceScopeFactory scopes,
        IOptionsMonitor<SlackOptions> slackOptions,
        IOptionsMonitor<DiscordOptions> discordOptions,
        ISecretResolver secrets,
        IHostEnvironment env,
        Foundry.Core.Services.Diagnostics.IWorkerHeartbeatRegistry heartbeats,
        ILogger<SlackHeartbeat> log)
    {
        _slack = slack;
        _scopes = scopes;
        _slackOptions = slackOptions;
        _discordOptions = discordOptions;
        _secrets = secrets;
        _env = env;
        _heartbeats = heartbeats;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_slack.Enabled)
        {
            _heartbeats.Beat(HeartbeatName, "inert (Slack disabled)");
            return;
        }

        try
        {
            await _slack.EnsureInitializedAsync(stoppingToken);
            await PostBootBannerAsync(stoppingToken);

            var minutes = _slackOptions.CurrentValue.HeartbeatIntervalMinutes;
            if (minutes <= 0)
            {
                _heartbeats.Beat(HeartbeatName, "boot banner only (heartbeat interval <= 0)");
                return; // boot banner only
            }

            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, minutes)));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                _heartbeats.Beat(HeartbeatName, "posted status");
                await PostStatusAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Slack heartbeat loop ended unexpectedly.");
            _heartbeats.Error(HeartbeatName, ex.Message);
        }
    }

    private async Task PostBootBannerAsync(CancellationToken ct)
    {
        var discordOn = _discordOptions.CurrentValue.Enabled
            && _secrets.Resolve("Discord:BotToken", _discordOptions.CurrentValue.BotTokenEnvVar) is not null;
        var banner =
            $":wave: *Foundry.Core is up*  -  env=`{_env.EnvironmentName}` . host=`{Environment.MachineName}` . "
            + $"{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC . Discord {(discordOn ? "on" : "off")} . Slack on. "
            + "Coin activity, payments, builds and errors will post to the relevant channels.";
        await _slack.PostAsync(SlackChannelKind.Server, banner, ct);
        // Follow the banner with an immediate status snapshot so the first beat carries real numbers.
        await PostStatusAsync(ct);
    }

    private async Task PostStatusAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            int queued = await db.CoinRequests.CountAsync(c => c.Status == CoinRequestStatus.Queued, ct);
            int building = await db.CoinRequests.CountAsync(c => c.Status == CoinRequestStatus.Building, ct);
            int ready = await db.CoinRequests.CountAsync(c => c.Status == CoinRequestStatus.Ready, ct);
            int failed = await db.CoinRequests.CountAsync(c => c.Status == CoinRequestStatus.Failed, ct);
            int channels = await db.CoinRequests.CountAsync(c => c.DiscordChannelId != null, ct);
            int linked = await db.DiscordUserLinks.CountAsync(ct);

            var line =
                $":bar_chart: status  -  queued={queued} . building={building} . ready={ready} . failed={failed} "
                + $". discord-linked={linked} . coin-channels={channels}";
            await _slack.PostAsync(SlackChannelKind.Server, line, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Slack heartbeat status query failed.");
        }
    }
}
