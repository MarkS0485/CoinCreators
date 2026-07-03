using Foundry.Core.Areas.Admin.Services;
using Foundry.Core.Models.Business;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Email;
using Foundry.Core.Services.Github;
using Foundry.Core.Services.Payments;
using Foundry.Core.Services.Settings;
using Foundry.Core.Services.Slack;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Setup;

/// <summary>
/// Default <see cref="IReadinessChecks"/>: evaluates each go-live check against the LIVE overlaid options
/// (<see cref="IOptionsMonitor{TOptions}"/>) plus the payment pools, secret resolver and Identity store, so
/// operator edits at <c>/Admin/Settings</c> or in the setup wizard are reflected at once.
///
/// Scoped: it touches <see cref="UserManager{TUser}"/> (which uses the scoped DbContext) and the scoped
/// <see cref="ISecretResolver"/> path. <c>StartupValidator</c> consumes it through a fresh scope.
/// </summary>
public sealed class ReadinessChecks(
    IOptionsMonitor<AdminOptions> adminOptions,
    IOptionsMonitor<EmailSettings> emailOptions,
    IOptionsMonitor<BusinessOptions> businessOptions,
    IOptionsMonitor<BuildEngineOptions> buildOptions,
    IOptionsMonitor<GitHubOptions> gitHubOptions,
    IOptionsMonitor<DiscordOptions> discordOptions,
    IOptionsMonitor<SlackOptions> slackOptions,
    PaymentPoolProvider paymentPools,
    ISecretResolver secrets,
    UserManager<IdentityUser> userManager) : IReadinessChecks
{
    public async Task<ReadinessReport> EvaluateAsync(CancellationToken ct = default)
    {
        var items = new List<ReadinessItem>();

        // --- Admin account / allowlist ---
        // Ready when a real (non-placeholder) operator email is allow-listed OR an account already holds the
        // Admin role. Either is enough for the site to have an operator; the wizard creates the first one.
        var admins = await userManager.GetUsersInRoleAsync(AdminOptions.RoleName);
        var allowlisted = (adminOptions.CurrentValue.Emails ?? [])
            .Where(e => !string.IsNullOrWhiteSpace(e) && !IsPlaceholder(e))
            .ToList();
        var adminOk = admins.Count > 0 || allowlisted.Count > 0;
        items.Add(new ReadinessItem(
            "admin",
            "Admin operator account",
            adminOk,
            adminOk
                ? (admins.Count > 0 ? $"{admins.Count} account(s) hold the Admin role." : "An operator email is allow-listed.")
                : "No Admin account exists and no real operator email is allow-listed."));

        // --- Business identity ---
        var biz = businessOptions.CurrentValue;
        var bizOk = !string.IsNullOrWhiteSpace(biz.Name)
            && !string.IsNullOrWhiteSpace(biz.Email)
            && !biz.Email.Contains(".example", StringComparison.OrdinalIgnoreCase)
            && !biz.Email.Contains("example.com", StringComparison.OrdinalIgnoreCase);
        items.Add(new ReadinessItem(
            "business",
            "Business identity",
            bizOk,
            bizOk ? $"{biz.Name} <{biz.Email}>" : "Business name or contact email is empty or a placeholder."));

        // --- Email sender (configured to send, or deliberately LogOnly) ---
        var email = emailOptions.CurrentValue;
        var emailPassword = secrets.Resolve("Email:Password", "Email__Password") ?? email.Password;
        var emailConfigured = !string.IsNullOrWhiteSpace(emailPassword) && !string.IsNullOrWhiteSpace(email.FromAddress);
        var emailOk = email.LogOnly || emailConfigured;
        items.Add(new ReadinessItem(
            "email",
            "Email delivery",
            emailOk,
            email.LogOnly
                ? "LogOnly  -  emails are logged, not sent (fine for a dev box; configure SMTP for go-live)."
                : (emailConfigured ? "SMTP token + from-address set." : "LogOnly is off but the SMTP token or from-address is missing  -  sends will fail.")));

        // --- Payment pools (at least one coin with a usable pool) ---
        var coins = paymentPools.EnabledCoins();
        var paymentsOk = coins.Count > 0;
        items.Add(new ReadinessItem(
            "payments",
            "Payment receive pool",
            paymentsOk,
            paymentsOk
                ? $"Offering: {string.Join(", ", coins)}."
                : "No coin has a usable public receive-address pool  -  checkout cannot offer any coin."));

        // --- Build base trees (at least one buildable family) ---
        var bases = buildOptions.CurrentValue.BaseTrees;
        var buildableBases = bases.Count == 0
            ? 0
            : bases.Count(b => (!string.IsNullOrWhiteSpace(b.Value.Path) && Directory.Exists(b.Value.Path))
                               || b.Value.CanAutoClone(buildOptions.CurrentValue.AutoClone));
        var basesOk = buildableBases > 0;
        items.Add(new ReadinessItem(
            "bases",
            "Buildable base tree",
            basesOk,
            basesOk
                ? $"{buildableBases} base family(ies) on disk or auto-cloneable."
                : "No coin family can be built in-app (no base tree on disk and none auto-cloneable)."));

        // --- Discord (only when enabled) ---
        var discord = discordOptions.CurrentValue;
        if (discord.Enabled)
        {
            var hasBot = secrets.TryResolve("Discord:BotToken", discord.BotTokenEnvVar, out _, out _);
            var hasSecret = secrets.TryResolve("Discord:ClientSecret", discord.ClientSecretEnvVar, out _, out _);
            var discordOk = hasBot && hasSecret
                && !string.IsNullOrWhiteSpace(discord.GuildId)
                && !string.IsNullOrWhiteSpace(discord.ClientId);
            items.Add(new ReadinessItem(
                "discord",
                "Discord integration",
                discordOk,
                discordOk ? "Bot token, client secret, guild id and client id all set."
                          : "Discord is enabled but the bot token, client secret, guild id or client id is missing."));
        }

        // --- Slack (only when enabled) ---
        var slack = slackOptions.CurrentValue;
        if (slack.Enabled)
        {
            var slackOk = secrets.TryResolve("Slack:Token", slack.TokenEnvVar, out _, out _);
            items.Add(new ReadinessItem(
                "slack",
                "Slack integration",
                slackOk,
                slackOk ? "Slack token set." : "Slack is enabled but the Slack token is missing."));
        }

        // --- GitHub (only when enabled) ---
        var gh = gitHubOptions.CurrentValue;
        if (gh.Enabled)
        {
            var hasToken = secrets.TryResolve("GitHub:Token", gh.TokenEnvVar, out _, out _);
            var ghOk = gh.IsConfigured && hasToken;
            items.Add(new ReadinessItem(
                "github",
                "GitHub provisioning",
                ghOk,
                ghOk ? $"Org '{gh.Org}' + token set."
                     : "GitHub is enabled but the org is a placeholder or the token is missing."));
        }

        // The hard-block set the first-run gate insists on: admin + business identity + at least one pool.
        var requiredMet = adminOk && bizOk && paymentsOk;
        return new ReadinessReport(items, requiredMet);
    }

    private static bool IsPlaceholder(string email)
        => email.Contains("example.com", StringComparison.OrdinalIgnoreCase)
        || email.Contains(".example", StringComparison.OrdinalIgnoreCase);
}
