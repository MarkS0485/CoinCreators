using Foundry.Core.Areas.Admin.Services;
using Foundry.Core.Models.Business;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Email;
using Foundry.Core.Services.Github;
using Foundry.Core.Services.Payments;
using Foundry.Core.Services.Settings;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Startup;

/// <summary>
/// Boot-time go-live config check (hosted service, mirroring <see cref="AdminSeeder"/>'s pattern).
/// Emits clear WARNING log lines when configuration that matters for a real deployment is missing
/// or still on placeholder values: admin allowlist, email sender, payment pools, and build base
/// trees. It never throws out of the host — these are advisory warnings, not hard failures, so a
/// dev box (LogOnly email, no base tree, etc.) still starts cleanly with a readable checklist.
/// </summary>
public sealed class StartupValidator(
    IOptions<AdminOptions> adminOptions,
    IOptions<EmailSettings> emailOptions,
    IOptions<BusinessOptions> businessOptions,
    IOptions<BuildEngineOptions> buildOptions,
    IOptions<GitHubOptions> gitHubOptions,
    IOptions<DiscordOptions> discordOptions,
    IOptions<SlackOptions> slackOptions,
    GitHubTokenValidator gitHubTokenValidator,
    PaymentPoolProvider paymentPools,
    ISecretResolver secrets,
    Foundry.Core.Services.Notifications.NotificationDispatcher notifications,
    IHostEnvironment env,
    ILogger<StartupValidator> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var warnings = new List<string>();

            // --- Admin allowlist ---
            var emails = adminOptions.Value.Emails ?? [];
            var realAdmins = emails
                .Where(e => !string.IsNullOrWhiteSpace(e) && !IsPlaceholder(e))
                .ToList();
            if (realAdmins.Count == 0)
            {
                warnings.Add("Admin:Emails has no real operator address (empty or example.com placeholders) — " +
                             "no one will be granted the Admin role. Add a registered account's email and restart.");
            }

            // --- Email sender ---
            var email = emailOptions.Value;
            // The SMTP password is a SECRET (excluded from config) — resolve it the same way the sender does
            // (DB-encrypted-first → env), falling back to any appsettings-bound value.
            var emailPassword = secrets.Resolve("Email:Password", "Email__Password") ?? email.Password;
            if (email.LogOnly)
            {
                warnings.Add("Email:LogOnly is true — confirmation/reset/contact emails are LOGGED, not sent. " +
                             "Set a real SMTP token (Email:Password) and LogOnly:false for go-live.");
            }
            else if (string.IsNullOrWhiteSpace(emailPassword) || string.IsNullOrWhiteSpace(email.FromAddress))
            {
                warnings.Add("Email is not fully configured (missing Password or FromAddress) and LogOnly is false — " +
                             "sends will fail. Configure the SMTP token in appsettings.Production.json / user-secrets.");
            }

            // --- Business identity ---
            var biz = businessOptions.Value;
            if (string.IsNullOrWhiteSpace(biz.Email) || biz.Email.Contains(".example", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("Business:Email is empty or a placeholder — Contact-form messages and document footers " +
                             "will use the default. Set the real business email for go-live.");
            }

            // --- Payment pools ---
            var coins = paymentPools.EnabledCoins();
            if (coins.Count == 0)
            {
                warnings.Add("No payment coin has a usable receive-address pool — checkout cannot offer any coin. " +
                             "Populate payment-pools/*.json with valid public receive addresses.");
            }

            // --- Build base trees ---
            var bases = buildOptions.Value.BaseTrees;
            if (bases.Count == 0)
            {
                warnings.Add("BuildEngine:BaseTrees is empty — no coin family can be built in-app. " +
                             "Configure at least the Bitcoin base tree (Path, or Repo+Tag with AutoClone).");
            }
            else
            {
                foreach (var (name, bt) in bases)
                {
                    var hasPath = !string.IsNullOrWhiteSpace(bt.Path) && Directory.Exists(bt.Path);
                    var canClone = bt.CanAutoClone(buildOptions.Value.AutoClone);
                    if (!hasPath && !canClone)
                    {
                        warnings.Add($"Build base '{name}' has no on-disk tree and cannot auto-clone " +
                                     "(needs Path on disk, or AutoClone + Repo + Tag/Commit) — builds for this family will fail.");
                    }
                }
            }

            // --- Discord notifications (only when enabled) ---
            // Each warning names the EXACT config key or env var to set, so the operator never has to guess
            // which knob is wrong (Task 4).
            var discord = discordOptions.Value;
            if (discord.Enabled)
            {
                if (!secrets.TryResolve("Discord:BotToken", discord.BotTokenEnvVar, out _, out var botErr))
                    warnings.Add($"Discord:Enabled is true but the bot token is missing ({botErr}) — set env var '{discord.BotTokenEnvVar}' " +
                                 "to the bot token. Without it no roles/channels are created. (Bot needs MANAGE_ROLES + MANAGE_CHANNELS + CREATE_INSTANT_INVITE, and its role above the order roles.)");
                if (string.IsNullOrWhiteSpace(discord.GuildId))
                    warnings.Add("Discord:Enabled is true but Discord:GuildId is empty — set Discord:GuildId to your server's id, or no channels/roles can be created.");
                if (string.IsNullOrWhiteSpace(discord.ClientId))
                    warnings.Add("Discord:Enabled is true but Discord:ClientId is empty — set Discord:ClientId to the OAuth application id, or users can't connect their Discord.");
                if (!secrets.TryResolve("Discord:ClientSecret", discord.ClientSecretEnvVar, out _, out var secretErr))
                    warnings.Add($"Discord:Enabled is true but the OAuth client secret is missing ({secretErr}) — set env var '{discord.ClientSecretEnvVar}' to the OAuth2 client secret, or the Connect-Discord callback will fail.");
                if (string.IsNullOrWhiteSpace(discord.RedirectUri))
                    warnings.Add($"Discord:RedirectUri is empty — it will be derived from each request (fragile behind a proxy). Set it explicitly to the registered redirect " +
                                 $"(production: '{DiscordOptions.DefaultRedirectUri}'); it MUST match an OAuth2 → Redirect registered in the Discord developer portal.");
                if (string.IsNullOrWhiteSpace(discord.InviteChannelId))
                    warnings.Add("Discord:InviteChannelId is empty — the permanent server-invite link will fall back to the standing server channel, " +
                                 "and is skipped entirely if ops channels are off. Set Discord:InviteChannelId to a public channel id to guarantee the invite link.");
            }

            // --- Slack notifications (only when enabled) ---
            var slack = slackOptions.Value;
            if (slack.Enabled && !secrets.TryResolve("Slack:Token", slack.TokenEnvVar, out _, out var slackErr))
            {
                warnings.Add($"Slack:Enabled is true but the Slack token is missing ({slackErr}) — ops/forge errors won't be posted.");
            }

            // --- GitHub PAT least-privilege scope check (only when the GitHub feature is enabled) ---
            await ValidateGitHubTokenAsync(cancellationToken);

            if (warnings.Count == 0)
            {
                logger.LogInformation("Startup config check passed: admin allowlist, email, business identity, " +
                                      "payment pools and build base trees all look go-live ready.");
            }
            else
            {
                logger.LogWarning("Startup config check found {Count} go-live gap(s) (env={Env}):", warnings.Count, env.EnvironmentName);
                foreach (var w in warnings)
                {
                    logger.LogWarning("  GO-LIVE: {Warning}", w);
                }

                // Surface the go-live gaps to ops on boot (consolidated, one Server line). The dispatcher
                // is a singleton + O(1) enqueue; the writer drains it once it starts, so this is safe at
                // startup even though Slack delivery happens slightly later.
                notifications.OpsInfo(SlackChannelKind.Server,
                    $":warning: startup config — {warnings.Count} go-live gap(s) (env={env.EnvironmentName}):\n• "
                    + string.Join("\n• ", warnings));
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Startup config validation threw; the site will start regardless.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// When the GitHub feature is enabled, validate that the operator's PAT (from the configured env var)
    /// is least-privilege (classic <c>repo</c> only). Logs the classification at the appropriate level —
    /// WARN on OverScoped/UnderScoped/Invalid — and NEVER blocks startup. The token value is never read into
    /// a log line; only the verdict and the public scope names are emitted.
    /// </summary>
    private async Task ValidateGitHubTokenAsync(CancellationToken ct)
    {
        try
        {
            var gh = gitHubOptions.Value;
            if (!gh.Enabled)
            {
                return; // Feature off — nothing to validate (the provisioner no-ops cleanly too).
            }

            var token = secrets.Resolve("GitHub:Token", gh.TokenEnvVar);
            var status = await gitHubTokenValidator.ValidateAsync(token, gh.Private, ct);

            var scopes = status.GrantedScopes.Length > 0 ? string.Join(", ", status.GrantedScopes) : "(none reported)";
            switch (status.Classification)
            {
                case GitHubTokenClassification.Ok:
                    logger.LogInformation(
                        "GitHub PAT scope check: OK — least-privilege (granted: {Scopes}).", scopes);
                    break;
                case GitHubTokenClassification.OverScoped:
                    logger.LogWarning(
                        "GitHub PAT scope check: OVER-SCOPED — offending scopes: {Offending}. {Guidance}",
                        string.Join(", ", status.OffendingScopes), status.Guidance);
                    break;
                case GitHubTokenClassification.UnderScoped:
                    logger.LogWarning(
                        "GitHub PAT scope check: UNDER-SCOPED (granted: {Scopes}). {Guidance}", scopes, status.Guidance);
                    break;
                case GitHubTokenClassification.Invalid:
                    logger.LogWarning("GitHub PAT scope check: INVALID — {Guidance}", status.Guidance);
                    break;
                case GitHubTokenClassification.NoToken:
                    logger.LogWarning(
                        "GitHub PAT scope check: NO TOKEN in env var '{EnvVar}' while GitHub:Enabled=true — repo provisioning will be skipped. {Guidance}",
                        gh.TokenEnvVar, status.Guidance);
                    break;
                default: // Unverifiable
                    logger.LogInformation("GitHub PAT scope check: UNVERIFIABLE — {Guidance}", status.Guidance);
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Host shutting down — nothing to do.
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "GitHub PAT scope check could not complete; startup continues regardless.");
        }
    }

    private static bool IsPlaceholder(string email)
        => email.Contains("example.com", StringComparison.OrdinalIgnoreCase)
        || email.Contains(".example", StringComparison.OrdinalIgnoreCase);
}
