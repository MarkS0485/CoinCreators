using Foundry.Core.Data;
using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Settings;
using Foundry.Core.Services.Slack;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Operator view of the Discord + Slack notification integrations: enabled state, whether each secret is
/// present in its env var (the VALUE is never read into the view), the per-coin channel + link counts, and
/// "send test" actions. Mirrors <see cref="GithubController"/>  -  config + health, never the secret itself.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public sealed class NotificationsController(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    IOptionsMonitor<DiscordOptions> discordOptions,
    IOptionsMonitor<SlackOptions> slackOptions,
    IDiscordClient discord,
    ISlackNotifier slack,
    ISecretResolver secrets,
    ILogger<NotificationsController> logger) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var vm = await BuildViewModelAsync(ct);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TestSlack(SlackChannelKind kind, CancellationToken ct)
    {
        if (!slack.Enabled)
        {
            TempData["Error"] = "Slack is disabled (Slack:Enabled=false)  -  nothing to send.";
            return RedirectToAction(nameof(Index));
        }
        var ok = await slack.PostAsync(kind, $" Foundry test message to the {kind} channel.", ct);
        TempData[ok ? "Message" : "Error"] = ok
            ? $"Test message posted to the {kind} Slack channel."
            : $"Failed to post the test message to the {kind} Slack channel (check the token scopes and logs).";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TestDiscord(string? channelId, CancellationToken ct)
    {
        if (!discord.Enabled)
        {
            TempData["Error"] = "Discord is disabled (Discord:Enabled=false)  -  nothing to send.";
            return RedirectToAction(nameof(Index));
        }
        if (string.IsNullOrWhiteSpace(channelId))
        {
            TempData["Error"] = "Enter a Discord channel id to post a test message to.";
            return RedirectToAction(nameof(Index));
        }
        var ok = await discord.PostMessageAsync(channelId.Trim(), " Foundry test message.", ct);
        TempData[ok ? "Message" : "Error"] = ok
            ? "Test message posted to the Discord channel."
            : "Failed to post to that Discord channel (check the bot token, the id, and the logs).";
        logger.LogInformation("Admin sent a Discord test message to channel {Channel}: {Result}", channelId, ok);
        return RedirectToAction(nameof(Index));
    }

    private async Task<NotificationsViewModel> BuildViewModelAsync(CancellationToken ct)
    {
        var d = discordOptions.CurrentValue;
        var s = slackOptions.CurrentValue;

        var discordVm = new DiscordConfigVm(
            Enabled: d.Enabled,
            BotTokenEnvVar: d.BotTokenEnvVar,
            BotTokenPresent: secrets.Resolve("Discord:BotToken", d.BotTokenEnvVar) is not null,
            GuildId: d.GuildId,
            CategoryId: d.CategoryId,
            ClientId: d.ClientId,
            ClientSecretPresent: secrets.Resolve("Discord:ClientSecret", d.ClientSecretEnvVar) is not null,
            RedirectUri: d.RedirectUri);

        var slackVm = new SlackConfigVm(
            Enabled: s.Enabled,
            TokenEnvVar: s.TokenEnvVar,
            TokenPresent: secrets.Resolve("Slack:Token", s.TokenEnvVar) is not null,
            AutoCreateChannels: s.AutoCreateChannels,
            ForgeChannel: s.ForgeChannel,
            StackChannel: s.StackChannel,
            SystemsChannel: s.SystemsChannel,
            ServerChannel: s.ServerChannel);

        var channelCount = await db.CoinRequests.CountAsync(c => c.DiscordChannelId != null, ct);
        var links = await db.DiscordUserLinks
            .OrderByDescending(l => l.LinkedUtc)
            .Take(100)
            .ToListAsync(ct);

        var emails = await ResolveEmailsAsync(links.Select(l => l.UserId), ct);
        var linkRows = links
            .Select(l => new DiscordLinkRow(
                emails.GetValueOrDefault(l.UserId, "(unknown)"),
                l.DiscordUsername,
                l.DiscordUserId,
                l.GuildMember,
                l.LinkedUtc))
            .ToList();

        return new NotificationsViewModel(discordVm, slackVm, channelCount, linkRows);
    }

    private async Task<Dictionary<string, string>> ResolveEmailsAsync(IEnumerable<string> userIds, CancellationToken ct)
    {
        var ids = userIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<string, string>();
        return await userManager.Users
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Email ?? "(no email)", ct);
    }
}

/// <summary>View model for the admin notifications page.</summary>
public sealed record NotificationsViewModel(
    DiscordConfigVm Discord, SlackConfigVm Slack, int ChannelCount, IReadOnlyList<DiscordLinkRow> Links);

public sealed record DiscordConfigVm(
    bool Enabled, string BotTokenEnvVar, bool BotTokenPresent, string GuildId, string? CategoryId,
    string ClientId, bool ClientSecretPresent, string RedirectUri);

public sealed record SlackConfigVm(
    bool Enabled, string TokenEnvVar, bool TokenPresent, bool AutoCreateChannels,
    string ForgeChannel, string StackChannel, string SystemsChannel, string ServerChannel);

public sealed record DiscordLinkRow(string Email, string? Username, string DiscordUserId, bool GuildMember, DateTime LinkedUtc);
