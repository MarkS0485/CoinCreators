using Microsoft.EntityFrameworkCore;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Discord;
using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Slack;

namespace Foundry.Core.Services.Notifications;

/// <summary>
/// Drains the <see cref="NotificationDispatcher"/> channels and performs the actual Discord/Slack delivery,
/// off the request/build path. One hosted instance for the app's lifetime; two single-reader drain loops
/// (Discord + Slack) run in parallel via <see cref="Task.WhenAll"/>.
///
/// For each Discord item it opens a DB scope, resolves the coin -> owner -> channel (lazily CREATING the
/// channel if the owner is now Discord-linked and one doesn't yet exist  -  idempotent on
/// <see cref="CoinRequest.DiscordChannelId"/>), then posts. For each Slack item it routes by concern via
/// <see cref="ISlackNotifier"/>. Everything is best-effort: a failed delivery is logged and dropped  -  the
/// persisted row is the source of truth.
/// </summary>
public sealed class NotificationWriter : BackgroundService
{
    private readonly NotificationDispatcher _dispatcher;
    private readonly IServiceScopeFactory _scopes;
    private readonly IDiscordClient _discord;
    private readonly DiscordOpsChannels _opsChannels;
    private readonly DiscordOrderProvisioner _provisioner;
    private readonly ISlackNotifier _slack;
    private readonly ILogger<NotificationWriter> _log;

    public NotificationWriter(
        NotificationDispatcher dispatcher,
        IServiceScopeFactory scopes,
        IDiscordClient discord,
        DiscordOpsChannels opsChannels,
        DiscordOrderProvisioner provisioner,
        ISlackNotifier slack,
        ILogger<NotificationWriter> log)
    {
        _dispatcher = dispatcher;
        _scopes = scopes;
        _discord = discord;
        _opsChannels = opsChannels;
        _provisioner = provisioner;
        _slack = slack;
        _log = log;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.WhenAll(
            DrainDiscordAsync(stoppingToken),
            DrainSlackAsync(stoppingToken));

    private async Task DrainDiscordAsync(CancellationToken ct)
    {
        var reader = _dispatcher.Discord.Reader;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await reader.WaitToReadAsync(ct)) break;
                while (reader.TryRead(out var item))
                    await DeliverDiscordAsync(item, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogError(ex, "Notification: Discord drain loop error; continuing.");
                try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch { break; }
            }
        }
    }

    private async Task DrainSlackAsync(CancellationToken ct)
    {
        var reader = _dispatcher.Slack.Reader;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await reader.WaitToReadAsync(ct)) break;
                while (reader.TryRead(out var item))
                {
                    // Best-effort; the notifier swallows its own failures and returns false.
                    await _slack.PostAsync(item.Kind, item.Text, ct);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogError(ex, "Notification: Slack drain loop error; continuing.");
                try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch { break; }
            }
        }
    }

    private async Task DeliverDiscordAsync(DiscordNotification item, CancellationToken ct)
    {
        if (!_discord.Enabled) return; // disabled => drain-and-discard

        // Standing/ops channel (the Discord mirror of a Slack ops channel)  -  no coin/DB lookup.
        if (item.StandingChannel is { } kind)
        {
            try
            {
                var opsChannelId = _opsChannels.Get(kind);
                if (opsChannelId is null) return; // initializer hasn't resolved it (or ops channels off)  -  drop
                await _discord.PostMessageAsync(opsChannelId, item.Text, ct);
            }
            catch (OperationCanceledException) { /* shutting down */ }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Notification: failed to deliver ops message to Discord {Kind}.", kind);
            }
            return;
        }

        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var coin = await db.CoinRequests.FirstOrDefaultAsync(c => c.Id == item.CoinRequestId, ct);
            if (coin is null)
            {
                _log.LogDebug("Notification: coin {Id} no longer exists; dropping {Event}.", item.CoinRequestId, item.Event);
                return;
            }

            var channelId = await ResolveChannelAsync(db, coin, ct);
            if (channelId is null) return; // owner not linked yet / create failed  -  drop (will retry on next event)

            await _discord.PostMessageAsync(channelId, item.Text, ct);
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Notification: failed to deliver {Event} for coin {Id}.", item.Event, item.CoinRequestId);
        }
    }

    /// <summary>
    /// Return the coin's Discord channel id, creating its ROLE + CHANNEL on demand (Task 12) when the owner is
    /// Discord-linked and they don't exist yet, and ensuring the owner holds the order role. Idempotent: the
    /// persisted <see cref="CoinRequest.DiscordRoleId"/>/<see cref="CoinRequest.DiscordChannelId"/> short-circuit
    /// the creation, so a retry/crash never makes a duplicate role or channel.
    /// </summary>
    private async Task<string?> ResolveChannelAsync(AppDbContext db, CoinRequest coin, CancellationToken ct)
    {
        // If the channel already exists we still want the owner to hold the role (cheap + idempotent), but
        // when they're unlinked there's no point provisioning anything yet.
        var link = await db.DiscordUserLinks.FirstOrDefaultAsync(l => l.UserId == coin.OwnerUserId, ct);
        if (link is null)
            return coin.DiscordChannelId; // owner not linked: post only if a channel somehow already exists

        return await _provisioner.EnsureOrderAccessAsync(db, coin, link.DiscordUserId, ct);
    }
}
