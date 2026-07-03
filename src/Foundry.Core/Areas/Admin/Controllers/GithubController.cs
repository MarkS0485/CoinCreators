using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Github;
using Foundry.Core.Services.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Operator view of the post-build GitHub provisioning feature: the configuration + PAT least-privilege
/// health (reusing <see cref="GitHubTokenValidator"/> exactly as <c>StartupValidator</c>/Dashboard do),
/// and the repos provisioned for finished builds (recorded <c>RepoUrl</c>, else the expected URL). A
/// guarded POST re-runs the token scope check. The token VALUE is never read into the view or a log line.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class GithubController(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    IOptionsMonitor<GitHubOptions> options,
    GitHubTokenValidator tokenValidator,
    ISecretResolver secrets,
    ILogger<GithubController> logger) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var vm = await BuildViewModelAsync(ct);
        return View(vm);
    }

    /// <summary>Re-run the PAT least-privilege scope check (same call the dashboard/startup make) and report it.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RevalidateToken(CancellationToken ct)
    {
        var opts = options.CurrentValue;
        if (!opts.Enabled)
        {
            TempData["Error"] = "GitHub provisioning is disabled (GitHub:Enabled=false)  -  nothing to validate.";
            return RedirectToAction(nameof(Index));
        }

        var token = secrets.Resolve("GitHub:Token", opts.TokenEnvVar);
        var status = await tokenValidator.ValidateAsync(token, opts.Private, ct);

        logger.LogInformation("Admin re-validated GitHub PAT scopes: {Classification}", status.Classification);

        var scopes = status.OffendingScopes.Length > 0
            ? $" Offending: {string.Join(", ", status.OffendingScopes)}."
            : string.Empty;
        var msg = $"GitHub token re-validated: {status.Classification}.{scopes} {status.Guidance}";
        if (status.Classification == GitHubTokenClassification.Ok)
        {
            TempData["Message"] = msg;
        }
        else
        {
            TempData["Error"] = msg;
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<GithubViewModel> BuildViewModelAsync(CancellationToken ct)
    {
        var opts = options.CurrentValue;
        var token = secrets.Resolve("GitHub:Token", opts.TokenEnvVar);

        // Token health  -  only meaningful when the feature is on; reuse the validator unchanged.
        // (The token value never leaves this method; only the verdict + public scope names surface.)
        GitHubTokenStatus? status = null;
        if (opts.Enabled)
        {
            status = await tokenValidator.ValidateAsync(token, opts.Private, ct);
        }

        var config = new GithubConfigVm(
            Enabled: opts.Enabled,
            Org: opts.Org,
            Private: opts.Private,
            Visibility: opts.Visibility,
            IncludeDemo: opts.IncludeDemo,
            IsConfigured: opts.IsConfigured,
            TokenEnvVar: opts.TokenEnvVar,
            TokenPresent: !string.IsNullOrWhiteSpace(token),
            CommandTimeoutSeconds: opts.CommandTimeoutSeconds);

        var repos = await BuildRepoRowsAsync(opts, ct);
        return new GithubViewModel(config, status, repos);
    }

    /// <summary>
    /// Source the repo list from the DB: every coin request that is Ready or already carries a recorded
    /// <c>RepoUrl</c>. The owning order (for OrderNumber) is resolved the same way the provision step does
    /// (latest order on the request). When the entity has no <c>RepoUrl</c> the URL is reconstructed from
    /// <c>{org}/{ordernumber}-{coinname}</c> using the provisioner's own naming scheme and flagged expected.
    /// </summary>
    private async Task<IReadOnlyList<GithubRepoRow>> BuildRepoRowsAsync(GitHubOptions opts, CancellationToken ct)
    {
        var requests = await db.CoinRequests
            .AsNoTracking()
            .Where(r => r.Status == CoinRequestStatus.Ready || r.RepoUrl != null)
            .OrderByDescending(r => r.BuildFinishedUtc ?? r.CreatedUtc)
            .Select(r => new
            {
                r.Id, r.Name, r.Ticker, r.OwnerUserId, r.RepoUrl, r.RepoAccessGranted, r.BuildFinishedUtc,
                OrderNumber = db.Orders
                    .Where(o => o.CoinRequestId == r.Id)
                    .OrderByDescending(o => o.CreatedUtc)
                    .Select(o => o.OrderNumber)
                    .FirstOrDefault(),
            })
            .Take(500)
            .ToListAsync(ct);

        var emails = await ResolveEmailsAsync(requests.Select(r => r.OwnerUserId), ct);

        var rows = new List<GithubRepoRow>(requests.Count);
        foreach (var r in requests)
        {
            var orderNumber = string.IsNullOrWhiteSpace(r.OrderNumber) ? $"REQ-{r.Id}" : r.OrderNumber;
            var repoName = GitHubProvisionStep.BuildRepoName(orderNumber, r.Name, r.Id);

            string? repoUrl;
            bool expected;
            if (!string.IsNullOrWhiteSpace(r.RepoUrl))
            {
                repoUrl = r.RepoUrl;
                expected = false;
            }
            else if (opts.IsConfigured)
            {
                // Reconstruct from the org + naming scheme; clearly an EXPECTED (not-yet-confirmed) URL.
                repoUrl = $"https://github.com/{opts.Org}/{repoName}";
                expected = true;
            }
            else
            {
                repoUrl = null;
                expected = true;
            }

            rows.Add(new GithubRepoRow(
                CoinRequestId: r.Id,
                OrderNumber: string.IsNullOrWhiteSpace(r.OrderNumber) ? null : r.OrderNumber,
                CoinName: r.Name,
                Ticker: r.Ticker,
                RepoName: repoName,
                RepoUrl: repoUrl,
                IsExpected: expected,
                AccessGranted: r.RepoAccessGranted,
                OriginalBranch: GitHubProvisioner.OriginalBranch,
                ChangelogBranch: GitHubProvisioner.ChangelogBranch,
                OwnerEmail: emails.GetValueOrDefault(r.OwnerUserId, "(unknown)"),
                BuildFinishedUtc: r.BuildFinishedUtc));
        }

        return rows;
    }

    private async Task<Dictionary<string, string>> ResolveEmailsAsync(IEnumerable<string> userIds, CancellationToken ct)
    {
        var ids = userIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<string, string>();
        }

        return await userManager.Users
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Email ?? "(no email)", ct);
    }
}
