using System.Text;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Github;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build;

/// <summary>
/// Post-build step (WS6a): provision a private GitHub repo for a successful PAID build and grant the
/// customer access. Auto-registered via the IPostBuildStep assembly scan.
///
/// Behaviour: skip Demo builds (unless <c>GitHub:IncludeDemo</c>); resolve the build's
/// <see cref="Order"/> (an order with this <see cref="CoinRequest"/>) for its OrderNumber; create
/// repo <c>{OrderNumber}-{CoinName}</c> in the configured org, push the still-on-disk source on the
/// <c>original-coinbase</c> + <c>changelog</c> branches, and grant the customer read access. The
/// outcome is recorded on BOTH the <see cref="CoinRequest"/> and the linked <see cref="Order"/>
/// (<c>RepoUrl</c> / <c>RepoAccessGranted</c>).
///
/// RESILIENT + IDEMPOTENT: config-gated (no-op when disabled/unconfigured), reuses an existing repo,
/// short-circuits if this request already has a recorded <c>RepoUrl</c> AND access is settled, and
/// never throws out of the build loop (the worker also wraps each step in try/catch).
/// </summary>
public sealed class GitHubProvisionStep(
    AppDbContext db,
    GitHubProvisioner provisioner,
    IOptionsMonitor<GitHubOptions> options,
    NotificationDispatcher notifications,
    ILogger<GitHubProvisionStep> logger) : IPostBuildStep
{
    public async Task RunAsync(PostBuildContext context, CancellationToken ct)
    {
        var opts = options.CurrentValue;
        var request = context.Request;

        if (!opts.Enabled || !opts.IsConfigured)
        {
            context.Log.AppendLine("GitHub: repo provisioning disabled/unconfigured  -  skipped.");
            return;
        }

        // Paid-only by default. Demo coins don't get a repo unless the operator opts in.
        if (request.Tier == CoinTier.Demo && !opts.IncludeDemo)
        {
            context.Log.AppendLine("GitHub: Demo build  -  repo provisioning skipped (GitHub:IncludeDemo=false).");
            return;
        }

        // Idempotent short-circuit: nothing left to do if we already provisioned + settled access.
        if (!string.IsNullOrWhiteSpace(request.RepoUrl) && request.RepoAccessGranted)
        {
            context.Log.AppendLine($"GitHub: already provisioned ({request.RepoUrl}) with access granted  -  skipped.");
            return;
        }

        // Resolve the order for the OrderNumber + a potential customer GitHub username.
        var order = await db.Orders
            .Where(o => o.CoinRequestId == request.Id)
            .OrderByDescending(o => o.CreatedUtc)
            .FirstOrDefaultAsync(ct);

        var orderNumber = order?.OrderNumber;
        if (string.IsNullOrWhiteSpace(orderNumber))
        {
            // Token-funded API builds (and any build without an order row) fall back to the request id.
            orderNumber = $"REQ-{request.Id}";
        }

        var repoName = BuildRepoName(orderNumber, request.Name, request.Id);
        var customerUser = ResolveCustomerGitHubUser(request, order);

        ProvisionResult result;
        try
        {
            result = await provisioner.ProvisionAsync(repoName, context.SourceDir, customerUser, context.Log, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Defence in depth  -  the provisioner already degrades gracefully, but never let GitHub block delivery.
            logger.LogError(ex, "GitHub provisioning threw for request {RequestId}", request.Id);
            notifications.OpsError(SlackChannelKind.Systems, $"GitHub provisioning threw for request {request.Id}", ex);
            context.Log.AppendLine($"GitHub: provisioning error (non-fatal): {ex.Message}");
            return;
        }

        if (result.RepoUrl is null)
        {
            // Disabled / unconfigured / could not create  -  already logged by the provisioner.
            return;
        }

        // Record on the request.
        request.RepoUrl = result.RepoUrl;
        request.RepoAccessGranted = result.AccessGranted;

        // Mirror onto the linked order so My Orders / receipts can show it too.
        if (order is not null)
        {
            order.RepoUrl = result.RepoUrl;
            order.RepoAccessGranted = result.AccessGranted;
        }

        if (!string.IsNullOrWhiteSpace(result.AccessInstructions))
        {
            context.Log.AppendLine("GitHub: " + result.AccessInstructions);
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation(
            "GitHub repo provisioned for request {RequestId}: {RepoUrl} (access granted: {Granted})",
            request.Id, result.RepoUrl, result.AccessGranted);

        // Lifecycle (Task 13): tell the customer's order channel that delivery happened. Posted to the
        // user's private order channel regardless of the ErrorsOnly ops policy (see EnqueueDiscord).
        notifications.EnqueueDiscord(request.Id, DiscordEvent.Delivered, result.AccessGranted
            ? $" **{request.Name}** ({request.Ticker}) delivered  -  your private repo is ready: {result.RepoUrl}"
            : $" **{request.Name}** ({request.Ticker}) delivered  -  repo: {result.RepoUrl}. We'll grant your access shortly.");
    }

    /// <summary>
    /// Build a sanitised repo name <c>{OrderNumber}-{CoinName}</c>. GitHub repo names allow letters,
    /// digits, '.', '-', '_'; everything else (incl. spaces) collapses to '-'. Falls back to the
    /// request id if the result is empty.
    /// </summary>
    internal static string BuildRepoName(string orderNumber, string coinName, int requestId)
    {
        var raw = $"{orderNumber}-{coinName}";
        var sb = new StringBuilder(raw.Length);
        char? last = null;
        foreach (var c in raw)
        {
            var ok = char.IsLetterOrDigit(c) || c is '.' or '-' or '_';
            var ch = ok ? c : '-';
            // Collapse runs of '-' for a tidy name.
            if (ch == '-' && last == '-') continue;
            sb.Append(ch);
            last = ch;
        }
        var name = sb.ToString().Trim('-', '.', '_');
        return string.IsNullOrWhiteSpace(name) ? $"coin-{requestId}" : name;
    }

    /// <summary>
    /// The customer's GitHub username, if the platform knows it. There is no dedicated column for it
    /// today (no migrations in this wave), so we read it from a documented marker in the request's
    /// <see cref="CoinRequest.ExtraSpecNotes"/>  -  <c>github:USERNAME</c>  -  if the customer supplied one.
    /// Returns null otherwise, in which case the provisioner records access instructions instead.
    /// </summary>
    internal static string? ResolveCustomerGitHubUser(CoinRequest request, Order? order)
    {
        return ExtractGitHubMarker(request.ExtraSpecNotes);
    }

    private static string? ExtractGitHubMarker(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return null;
        }
        // Look for "github:<user>" (case-insensitive), user = GitHub-legal chars.
        const string key = "github:";
        var idx = notes.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }
        var start = idx + key.Length;
        var sb = new StringBuilder();
        for (var i = start; i < notes.Length; i++)
        {
            var c = notes[i];
            if (char.IsLetterOrDigit(c) || c == '-')
            {
                sb.Append(c);
            }
            else
            {
                break;
            }
        }
        var user = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(user) ? null : user;
    }
}
