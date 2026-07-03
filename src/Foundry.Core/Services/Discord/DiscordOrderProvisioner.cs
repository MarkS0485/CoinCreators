using Foundry.Core.Models;
using Microsoft.EntityFrameworkCore;
using Foundry.Core.Data;

namespace Foundry.Core.Services.Discord;

/// <summary>
/// One place that owns the per-ORDER Discord provisioning (Task 12), shared by the notification writer (which
/// lazily provisions on the first event for a coin whose owner is linked) and the OAuth callback (which
/// reconciles all of a freshly-linked user's orders). For one order it:
/// <list type="number">
/// <item>resolve-or-create the order's ROLE (<c>order-{Id}</c>), persisting <see cref="CoinRequest.DiscordRoleId"/>;</item>
/// <item>resolve-or-create the order's private CHANNEL (granting that role + the CoinCreatorsDev staff role),
/// persisting <see cref="CoinRequest.DiscordChannelId"/>;</item>
/// <item>assign the linked owner the order role so they SEE the channel (membership IS the access).</item>
/// </list>
/// Idempotent on the persisted ids; best-effort throughout (every Discord call degrades to null/false and is
/// logged, never thrown). Returns the resolved channel id (or null) so callers can post into it.
/// </summary>
public sealed class DiscordOrderProvisioner(IDiscordClient discord, ILogger<DiscordOrderProvisioner> log)
{
    /// <summary>The stable role/channel base name for an order. Channel names are slugified downstream.</summary>
    public static string OrderName(CoinRequest coin) => $"order-{coin.Id}";

    /// <summary>
    /// Ensure the order's role + channel exist (creating + persisting them on demand), then  -  when
    /// <paramref name="ownerDiscordUserId"/> is supplied  -  assign that user the order role. Saves any new ids
    /// via <paramref name="db"/>. Returns the channel id, or null when it could not be provisioned (Discord
    /// disabled / failure)  -  in which case the caller simply skips posting (it retries on the next event).
    /// </summary>
    public async Task<string?> EnsureOrderAccessAsync(
        AppDbContext db, CoinRequest coin, string? ownerDiscordUserId, CancellationToken ct)
    {
        if (!discord.Enabled) return null;

        var changed = false;

        // 1) Role: created once, reused thereafter (idempotency guard = persisted DiscordRoleId).
        if (string.IsNullOrWhiteSpace(coin.DiscordRoleId))
        {
            var roleId = await discord.CreateRoleAsync(OrderName(coin), ct);
            if (roleId is not null)
            {
                coin.DiscordRoleId = roleId;
                changed = true;
            }
            // If role creation failed we still proceed: a channel without an order-role overwrite is at
            // least visible to staff; the next event retries the role.
        }

        // 2) Channel: created once, granting the order role + CoinCreatorsDev (resolved inside the client).
        if (string.IsNullOrWhiteSpace(coin.DiscordChannelId))
        {
            var channelId = await discord.CreateCoinChannelAsync(OrderName(coin), coin.DiscordRoleId, ct);
            if (channelId is not null)
            {
                coin.DiscordChannelId = channelId;
                coin.DiscordChannelCreatedUtc = DateTime.UtcNow;
                changed = true;
                log.LogInformation("Discord: provisioned channel {Channel} (role {Role}) for coin {Id} ({Ticker}).",
                    channelId, coin.DiscordRoleId, coin.Id, coin.Ticker);
            }
        }

        if (changed) await db.SaveChangesAsync(ct);

        // 3) Assign the owner the order role (membership IS the access). Idempotent on Discord's side.
        if (!string.IsNullOrWhiteSpace(ownerDiscordUserId) && !string.IsNullOrWhiteSpace(coin.DiscordRoleId))
            await discord.AddMemberRoleAsync(ownerDiscordUserId!, coin.DiscordRoleId!, ct);

        return coin.DiscordChannelId;
    }
}
