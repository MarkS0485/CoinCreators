using Foundry.Core.Areas.Admin.Services;
using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Github;
using Foundry.Core.Services.Setup;
using Foundry.Core.Services.Settings;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Startup;

/// <summary>
/// Boot-time go-live config check (hosted service, mirroring <see cref="AdminSeeder"/>'s pattern).
/// Emits clear WARNING log lines when configuration that matters for a real deployment is missing
/// or still on placeholder values: admin allowlist, email sender, payment pools, and build base
/// trees. It never throws out of the host  -  these are advisory warnings, not hard failures, so a
/// dev box (LogOnly email, no base tree, etc.) still starts cleanly with a readable checklist.
///
/// The check logic now lives in the reusable <see cref="IReadinessChecks"/> (shared with the first-run
/// setup wizard + gate); this validator turns that structured report into the same WARNING log lines +
/// ops banner it always emitted, and keeps its own least-privilege GitHub PAT scope check on top.
/// </summary>
public sealed class StartupValidator(
    IServiceScopeFactory scopeFactory,
    IOptions<GitHubOptions> gitHubOptions,
    IOptions<DiscordOptions> discordOptions,
    GitHubTokenValidator gitHubTokenValidator,
    ISecretResolver secrets,
    Foundry.Core.Services.Notifications.NotificationDispatcher notifications,
    IHostEnvironment env,
    ILogger<StartupValidator> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            // ReadinessChecks is scoped (Identity + secret resolver)  -  resolve it through a fresh scope.
            ReadinessReport report;
            using (var scope = scopeFactory.CreateScope())
            {
                var readiness = scope.ServiceProvider.GetRequiredService<IReadinessChecks>();
                report = await readiness.EvaluateAsync(cancellationToken);
            }

            // Translate the structured gaps into the established WARNING lines (each names the knob to set).
            var warnings = new List<string>();
            foreach (var item in report.Gaps)
            {
                warnings.Add(item.Detail is { Length: > 0 } d ? $"{item.Label}: {d}" : item.Label);
            }

            // Extra Discord guidance the readiness report rolls into one line  -  the validator has always
            // surfaced the per-knob detail (redirect uri / invite channel), so keep emitting it when enabled.
            var discord = discordOptions.Value;
            if (discord.Enabled)
            {
                if (string.IsNullOrWhiteSpace(discord.RedirectUri))
                    warnings.Add($"Discord:RedirectUri is empty  -  it will be derived from each request (fragile behind a proxy). Set it explicitly to the registered redirect " +
                                 $"(production: '{DiscordOptions.DefaultRedirectUri}'); it MUST match an OAuth2 -> Redirect registered in the Discord developer portal.");
                if (string.IsNullOrWhiteSpace(discord.InviteChannelId))
                    warnings.Add("Discord:InviteChannelId is empty  -  the permanent server-invite link will fall back to the standing server channel, " +
                                 "and is skipped entirely if ops channels are off. Set Discord:InviteChannelId to a public channel id to guarantee the invite link.");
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
                    $":warning: startup config  -  {warnings.Count} go-live gap(s) (env={env.EnvironmentName}):\n- "
                    + string.Join("\n- ", warnings));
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
    /// is least-privilege (classic <c>repo</c> only). Logs the classification at the appropriate level  -
    /// WARN on OverScoped/UnderScoped/Invalid  -  and NEVER blocks startup. The token value is never read into
    /// a log line; only the verdict and the public scope names are emitted.
    /// </summary>
    private async Task ValidateGitHubTokenAsync(CancellationToken ct)
    {
        try
        {
            var gh = gitHubOptions.Value;
            if (!gh.Enabled)
            {
                return; // Feature off  -  nothing to validate (the provisioner no-ops cleanly too).
            }

            var token = secrets.Resolve("GitHub:Token", gh.TokenEnvVar);
            var status = await gitHubTokenValidator.ValidateAsync(token, gh.Private, ct);

            var scopes = status.GrantedScopes.Length > 0 ? string.Join(", ", status.GrantedScopes) : "(none reported)";
            switch (status.Classification)
            {
                case GitHubTokenClassification.Ok:
                    logger.LogInformation(
                        "GitHub PAT scope check: OK  -  least-privilege (granted: {Scopes}).", scopes);
                    break;
                case GitHubTokenClassification.OverScoped:
                    logger.LogWarning(
                        "GitHub PAT scope check: OVER-SCOPED  -  offending scopes: {Offending}. {Guidance}",
                        string.Join(", ", status.OffendingScopes), status.Guidance);
                    break;
                case GitHubTokenClassification.UnderScoped:
                    logger.LogWarning(
                        "GitHub PAT scope check: UNDER-SCOPED (granted: {Scopes}). {Guidance}", scopes, status.Guidance);
                    break;
                case GitHubTokenClassification.Invalid:
                    logger.LogWarning("GitHub PAT scope check: INVALID  -  {Guidance}", status.Guidance);
                    break;
                case GitHubTokenClassification.NoToken:
                    logger.LogWarning(
                        "GitHub PAT scope check: NO TOKEN in env var '{EnvVar}' while GitHub:Enabled=true  -  repo provisioning will be skipped. {Guidance}",
                        gh.TokenEnvVar, status.Guidance);
                    break;
                default: // Unverifiable
                    logger.LogInformation("GitHub PAT scope check: UNVERIFIABLE  -  {Guidance}", status.Guidance);
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Host shutting down  -  nothing to do.
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "GitHub PAT scope check could not complete; startup continues regardless.");
        }
    }
}
