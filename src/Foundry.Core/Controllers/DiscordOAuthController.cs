using System.Security.Claims;
using System.Security.Cryptography;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Discord;
using Foundry.Core.Services.Discord;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Controllers;

/// <summary>
/// The OAuth2 "Connect Discord" round-trip. The user is sent to Discord (scopes <c>identify</c> +
/// <c>guilds.join</c>); on return we exchange the code for their verified identity, force-join them to the
/// guild (so per-user channel overwrites actually make channels visible), persist the
/// <see cref="DiscordUserLink"/>, and reconcile their existing coins' channels (grant access + create any
/// that were deferred while they were unlinked). The callback URL is the stable <c>/discord/callback</c>
/// so it matches the redirect registered in the Discord developer portal.
///
/// CSRF is guarded by a data-protected, user-bound, short-lived state cookie compared against the
/// <c>state</c> Discord echoes back. Everything is best-effort past the link itself — a Discord hiccup
/// while reconciling channels never fails the connect.
/// </summary>
[Authorize]
[Route("discord")]
public sealed class DiscordOAuthController(
    AppDbContext db,
    IDiscordOAuthService oauth,
    IDiscordClient discord,
    IOptionsMonitor<DiscordOptions> options,
    IDataProtectionProvider dataProtection,
    ILogger<DiscordOAuthController> logger) : Controller
{
    private const string StateCookie = "discord_oauth_state";
    private static readonly TimeSpan StateTtl = TimeSpan.FromMinutes(10);
    private const int MaxChannelsToReconcile = 25;

    private IDataProtector Protector => dataProtection.CreateProtector("Foundry.Discord.OAuth.State.v1");
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    /// <summary>The page we send the user back to with a status message.</summary>
    private IActionResult BackToManage(string status)
    {
        TempData["StatusMessage"] = status;
        return Redirect("/Identity/Account/Manage/Discord");
    }

    [HttpGet("connect")]
    public IActionResult Connect()
    {
        if (!oauth.Enabled)
            return BackToManage("Discord connect isn't available right now.");

        var redirectUri = ResolveRedirectUri();

        // Random state, bound to this user + a timestamp, protected into a cookie and echoed to Discord.
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var payload = $"{UserId}|{state}|{DateTime.UtcNow.Ticks}";
        Response.Cookies.Append(StateCookie, Protector.Protect(payload), new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax, // sent on the top-level GET redirect back from Discord
            IsEssential = true,
            Expires = DateTimeOffset.UtcNow.Add(StateTtl),
        });

        return Redirect(oauth.BuildAuthorizeUrl(state, redirectUri));
    }

    [HttpGet("callback")]
    public async Task<IActionResult> Callback(string? code, string? state, string? error, CancellationToken ct)
    {
        // Consume the state cookie regardless of outcome.
        var protectedState = Request.Cookies[StateCookie];
        Response.Cookies.Delete(StateCookie);

        if (!string.IsNullOrEmpty(error))
            return BackToManage($"Discord connect was cancelled ({error}).");
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state) || string.IsNullOrEmpty(protectedState))
            return BackToManage("Discord connect failed (missing or expired request).");
        if (!ValidateState(protectedState, state))
            return BackToManage("Discord connect failed (security check).");

        var redirectUri = ResolveRedirectUri();
        var result = await oauth.ExchangeCodeAsync(code, redirectUri, ct);
        if (result is null)
            return BackToManage("Couldn't complete the Discord connection — please try again.");

        // Force-join the user to the guild so their channel overwrites become visible (idempotent).
        var joined = await discord.AddGuildMemberAsync(result.DiscordUserId, result.AccessToken, ct);

        // Upsert the link.
        var link = await db.DiscordUserLinks.FirstOrDefaultAsync(l => l.UserId == UserId, ct);
        if (link is null)
        {
            link = new DiscordUserLink { UserId = UserId };
            db.DiscordUserLinks.Add(link);
        }
        link.DiscordUserId = result.DiscordUserId;
        link.DiscordUsername = result.Username;
        link.LinkedUtc = DateTime.UtcNow;
        link.GuildMember = joined || link.GuildMember;
        await db.SaveChangesAsync(ct);

        await ReconcileChannelsAsync(result.DiscordUserId, ct);

        logger.LogInformation("Discord linked for user {UserId} (member={Member}).", UserId, link.GuildMember);
        return BackToManage(link.GuildMember
            ? "Discord connected — your coin channels are now available in the server."
            : "Discord connected. Join our server to see your coin channels.");
    }

    [HttpPost("disconnect")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Disconnect(CancellationToken ct)
    {
        var link = await db.DiscordUserLinks.FirstOrDefaultAsync(l => l.UserId == UserId, ct);
        if (link is null)
            return BackToManage("No Discord account was connected.");

        // Best-effort: remove the user's access from each of their coin channels.
        var channels = await db.CoinRequests
            .Where(c => c.OwnerUserId == UserId && c.DiscordChannelId != null)
            .Select(c => c.DiscordChannelId!)
            .ToListAsync(ct);
        foreach (var channelId in channels)
            await discord.RevokeUserChannelAccessAsync(channelId, link.DiscordUserId, ct);

        db.DiscordUserLinks.Remove(link);
        await db.SaveChangesAsync(ct);
        return BackToManage("Discord disconnected.");
    }

    // ---- helpers ----

    /// <summary>
    /// Grant the (re)linked Discord user access to every existing coin channel, and create channels for the
    /// user's coins that were deferred while they were unlinked (capped so a power user can't trigger a flood).
    /// </summary>
    private async Task ReconcileChannelsAsync(string discordUserId, CancellationToken ct)
    {
        if (!discord.Enabled) return;
        try
        {
            var coins = await db.CoinRequests
                .Where(c => c.OwnerUserId == UserId)
                .OrderByDescending(c => c.CreatedUtc)
                .ToListAsync(ct);

            var created = 0;
            var changed = false;
            foreach (var coin in coins)
            {
                if (!string.IsNullOrWhiteSpace(coin.DiscordChannelId))
                {
                    await discord.GrantUserChannelAccessAsync(coin.DiscordChannelId!, discordUserId, ct);
                    continue;
                }
                if (created >= MaxChannelsToReconcile) continue;

                var newId = await discord.CreateCoinChannelAsync($"{coin.Ticker}-{coin.Id}", discordUserId, ct);
                if (newId is null) continue;
                coin.DiscordChannelId = newId;
                coin.DiscordChannelCreatedUtc = DateTime.UtcNow;
                created++;
                changed = true;
                await discord.PostMessageAsync(newId,
                    $"👋 This channel will carry every update for **{coin.Name}** ({coin.Ticker}).", ct);
            }
            if (changed) await db.SaveChangesAsync(ct);
            if (coins.Count(c => string.IsNullOrWhiteSpace(c.DiscordChannelId)) > MaxChannelsToReconcile)
                logger.LogInformation("Discord: reconcile for user {UserId} capped at {Cap} new channels.", UserId, MaxChannelsToReconcile);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Discord: channel reconcile after connect failed for user {UserId}.", UserId);
        }
    }

    private bool ValidateState(string protectedState, string echoedState)
    {
        try
        {
            var parts = Protector.Unprotect(protectedState).Split('|');
            if (parts.Length != 3) return false;
            if (!string.Equals(parts[0], UserId, StringComparison.Ordinal)) return false;
            if (!string.Equals(parts[1], echoedState, StringComparison.Ordinal)) return false;
            if (!long.TryParse(parts[2], out var ticks)) return false;
            return DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc) <= StateTtl;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>The configured redirect URI, or the absolute URL of this controller's callback action.</summary>
    private string ResolveRedirectUri()
    {
        var configured = options.CurrentValue.RedirectUri;
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        return $"{Request.Scheme}://{Request.Host}/discord/callback";
    }
}
