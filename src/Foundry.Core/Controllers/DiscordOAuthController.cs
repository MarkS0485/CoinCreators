using System.Security.Claims;
using System.Security.Cryptography;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Discord;
using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Settings;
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
/// <c>state</c> Discord echoes back. Everything is best-effort past the link itself  -  a Discord hiccup
/// while reconciling channels never fails the connect.
/// </summary>
[Authorize]
[Route("discord")]
public sealed class DiscordOAuthController(
    AppDbContext db,
    IDiscordOAuthService oauth,
    IDiscordClient discord,
    DiscordOrderProvisioner provisioner,
    IOptionsMonitor<DiscordOptions> options,
    IDataProtectionProvider dataProtection,
    ISecretResolver secrets,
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
        {
            // Distinguish the cause for the operator (the user just sees the friendly line). The OAuth
            // service is "enabled" only when Discord:Enabled AND ClientId set AND the client-secret env var
            // resolves  -  name whichever is missing so this isn't a guessing game.
            var opts = options.CurrentValue;
            string adminReason;
            if (!opts.Enabled)
                adminReason = "Discord:Enabled is false.";
            else if (string.IsNullOrWhiteSpace(opts.ClientId))
                adminReason = "Discord:ClientId is empty.";
            else if (!secrets.TryResolve("Discord:ClientSecret", opts.ClientSecretEnvVar, out _, out var secretErr))
                adminReason = secretErr!;
            else
                adminReason = "OAuth connect is unavailable for an unknown reason.";
            logger.LogWarning("Discord connect blocked for user {UserId}: {Reason}", UserId, adminReason);
            return BackToManage("Discord connect isn't available right now. If you're the operator, check the logs for the exact reason.");
        }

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
        {
            // The state cookie is short-lived (10 min)  -  an expired/absent cookie is the usual cause here.
            logger.LogWarning("Discord callback for user {UserId} missing code/state/cookie (cookie likely expired).", UserId);
            return BackToManage("Discord connect timed out or the request was incomplete  -  please try connecting again.");
        }
        if (!ValidateState(protectedState, state))
        {
            logger.LogWarning("Discord callback for user {UserId} failed the anti-forgery state check.", UserId);
            return BackToManage("Discord connect failed a security check  -  please try connecting again.");
        }

        var redirectUri = ResolveRedirectUri();
        var exchange = await oauth.ExchangeCodeAsync(code, redirectUri, ct);
        if (exchange.Result is null)
        {
            // Precise admin diagnostic in the log; a cause-specific, friendly line to the user.
            logger.LogWarning("Discord connect failed for user {UserId}: {Error}  -  {Diagnostic}",
                UserId, exchange.Error, exchange.Diagnostic);
            return BackToManage(UserMessageFor(exchange.Error));
        }
        var result = exchange.Result;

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
            ? "Discord connected  -  your coin channels are now available in the server."
            : "Discord connected. Join our server to see your coin channels.");
    }

    [HttpPost("disconnect")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Disconnect(CancellationToken ct)
    {
        var link = await db.DiscordUserLinks.FirstOrDefaultAsync(l => l.UserId == UserId, ct);
        if (link is null)
            return BackToManage("No Discord account was connected.");

        // Best-effort: remove the user's per-order ROLE assignments so they lose channel access (membership IS
        // the access in the role model). We leave the roles + channels intact (they're per-order, not per-user).
        var roleIds = await db.CoinRequests
            .Where(c => c.OwnerUserId == UserId && c.DiscordRoleId != null)
            .Select(c => c.DiscordRoleId!)
            .ToListAsync(ct);
        foreach (var roleId in roleIds)
            await discord.RemoveMemberRoleAsync(link.DiscordUserId, roleId, ct);

        db.DiscordUserLinks.Remove(link);
        await db.SaveChangesAsync(ct);
        return BackToManage("Discord disconnected.");
    }

    /// <summary>Map a precise exchange failure to a clear, cause-specific user message.</summary>
    private static string UserMessageFor(DiscordOAuthError error) => error switch
    {
        DiscordOAuthError.MissingClientSecret =>
            "Discord connect isn't fully configured on our side yet  -  we've logged it. Please try again later.",
        DiscordOAuthError.TokenExchangeFailed =>
            "Discord couldn't verify the connection (this usually means the site's Discord redirect setting is off). We've logged it; please try again.",
        DiscordOAuthError.Transport =>
            "We couldn't reach Discord just now  -  please try connecting again in a moment.",
        _ => "Couldn't complete the Discord connection  -  please try again.",
    };

    // ---- helpers ----

    /// <summary>
    /// Reconcile a freshly-(re)linked user across ALL their orders (Task 12): for each order, ensure its role +
    /// channel exist and ASSIGN the user the order role so they see the channel (membership IS the access).
    /// Newly-provisioned channels get a welcome line. Capped so a power user can't trigger a creation flood;
    /// already-provisioned orders only re-grant the role (cheap + idempotent) and are NOT subject to the cap.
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

            var newlyProvisioned = 0;
            foreach (var coin in coins)
            {
                var alreadyHadChannel = !string.IsNullOrWhiteSpace(coin.DiscordChannelId);

                // Cap only the CREATION of brand-new channels; re-granting an existing order's role is unbounded.
                if (!alreadyHadChannel && newlyProvisioned >= MaxChannelsToReconcile)
                    continue;

                var channelId = await provisioner.EnsureOrderAccessAsync(db, coin, discordUserId, ct);
                if (!alreadyHadChannel && channelId is not null)
                {
                    newlyProvisioned++;
                    await discord.PostMessageAsync(channelId,
                        $" This channel will carry every update for **{coin.Name}** ({coin.Ticker}).", ct);
                }
            }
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

    /// <summary>
    /// The redirect URI sent to Discord on BOTH the authorize and the token-exchange call (they MUST match,
    /// and both must match a redirect registered in the developer portal). Priority:
    /// <list type="number">
    /// <item>the explicit <c>Discord:RedirectUri</c> config (preferred  -  survives reverse proxies);</item>
    /// <item>else the request's own scheme+host + <c>/discord/callback</c> (works for an unproxied dev box);</item>
    /// <item>else the production ROOT-domain default (<c>https://coincreators.co.uk/discord/callback</c>).</item>
    /// </list>
    /// The brand is served at ROOT (no path base), so the path is always the bare <c>/discord/callback</c>.
    /// </summary>
    private string ResolveRedirectUri()
    {
        var configured = options.CurrentValue.RedirectUri;
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        if (Request.Host.HasValue)
            return $"{Request.Scheme}://{Request.Host}/discord/callback";
        return DiscordOptions.DefaultRedirectUri;
    }
}
