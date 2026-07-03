using System.Net;
using System.Net.Http.Headers;

namespace Foundry.Core.Services.Github;

/// <summary>How a GitHub PAT's granted scopes rate against the least-privilege requirement.</summary>
public enum GitHubTokenClassification
{
    /// <summary>No token was found in the configured environment variable.</summary>
    NoToken,

    /// <summary>Least-privilege as required: classic <c>repo</c> (private-capable, create/update/push) and NOTHING destructive/over-scoped.</summary>
    Ok,

    /// <summary>The token carries one or more dangerous scopes beyond create/update/push (e.g. <c>delete_repo</c>, <c>admin:*</c>, <c>workflow</c>).</summary>
    OverScoped,

    /// <summary>The token cannot create/push the private coin repos (missing <c>repo</c>; e.g. <c>public_repo</c>-only when private is required).</summary>
    UnderScoped,

    /// <summary>GitHub rejected the token (401)  -  expired, revoked, or wrong.</summary>
    Invalid,

    /// <summary>Scopes could not be determined (empty <c>X-OAuth-Scopes</c> header  -  typical of a fine-grained PAT  -  or a transient network failure).</summary>
    Unverifiable,
}

/// <summary>
/// The result of validating the operator's GitHub PAT. Carries ONLY classification and scope names  -
/// never the token itself. Safe to log (scope names are public capability labels, not secrets) and to
/// surface read-only in the admin area.
/// </summary>
/// <param name="Classification">The overall verdict.</param>
/// <param name="GrantedScopes">The scopes GitHub reported as granted (from <c>X-OAuth-Scopes</c>), if any.</param>
/// <param name="OffendingScopes">The subset of granted scopes that are over-privileged (the deny-list hits).</param>
/// <param name="Guidance">Operator-facing guidance: the exact required scope and how to fix an off-spec token.</param>
public sealed record GitHubTokenStatus(
    GitHubTokenClassification Classification,
    string[] GrantedScopes,
    string[] OffendingScopes,
    string Guidance);

/// <summary>
/// Validates that the operator's GitHub PAT (read from the env var named by <see cref="GitHubOptions.TokenEnvVar"/>)
/// is LEAST-PRIVILEGE: a classic PAT with the <c>repo</c> scope only  -  enough to create, update and push the
/// private <c>{USERNAME}-{COINNAME}</c> coin repos, and NOTHING more. Classic <c>repo</c> deliberately does NOT
/// permit repo deletion (that needs the separate <c>delete_repo</c> scope, which must NOT be granted), so
/// <c>repo</c> alone is exactly create/update/push with no destructive capability.
///
/// It calls <c>GET https://api.github.com/user</c> and reads the <c>X-OAuth-Scopes</c> response header to learn
/// the granted scopes. The token is NEVER logged, NEVER stored, and NEVER placed in the returned
/// <see cref="GitHubTokenStatus"/>. Network/HTTP failures degrade to <see cref="GitHubTokenClassification.Unverifiable"/>
///  -  this method never throws out.
/// </summary>
public sealed class GitHubTokenValidator(
    IHttpClientFactory httpClientFactory,
    ILogger<GitHubTokenValidator> logger)
{
    /// <summary>Named <see cref="HttpClient"/> registered in <c>Program.cs</c> for GitHub API calls.</summary>
    public const string HttpClientName = "github-api";

    /// <summary>The single required scope for least-privilege create/update/push on PRIVATE repos.</summary>
    public const string RequiredScope = "repo";

    /// <summary>The narrower public-only repo scope  -  insufficient when private coin repos are required.</summary>
    private const string PublicRepoScope = "public_repo";

    /// <summary>
    /// Scopes that grant write power BEYOND create/update/push and therefore violate least-privilege.
    /// Any of these on the token flips the verdict to <see cref="GitHubTokenClassification.OverScoped"/>.
    /// Note: classic <c>repo</c> is NOT here  -  it is the required scope; deletion lives behind <c>delete_repo</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> DangerousScopes =
    [
        "delete_repo",        // destroy repos  -  the exact power we must withhold
        "admin:org",          // org-wide admin
        "admin:repo_hook",    // repo webhooks admin
        "admin:org_hook",     // org webhooks admin
        "admin:public_key",   // deploy/SSH keys admin
        "admin:gpg_key",      // GPG keys admin
        "admin:enterprise",   // enterprise admin
        "admin:ssh_signing_key",
        "workflow",           // edit GitHub Actions workflow files
        "write:packages",     // publish packages
        "delete:packages",    // delete packages
        "write:org",          // org membership/teams writes
        "user",               // full account write
        "write:user",         // profile writes
        "write:discussion",
        "gist",               // create/update gists
        "notifications",      // mark/manage notifications
        "codespace",          // create/manage codespaces
        "write:gpg_key",
        "write:public_key",
        "write:repo_hook",
    ];

    /// <summary>
    /// Validate <paramref name="token"/>. When <paramref name="token"/> is null/blank the verdict is
    /// <see cref="GitHubTokenClassification.NoToken"/> without any network call. Otherwise the GitHub API is
    /// queried and the verdict derived from the <c>X-OAuth-Scopes</c> header. Never throws; never logs/returns the token.
    /// </summary>
    public async Task<GitHubTokenStatus> ValidateAsync(string? token, bool requirePrivate, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return new GitHubTokenStatus(
                GitHubTokenClassification.NoToken, [], [],
                "No GitHub token is set. Export a classic PAT scoped to 'repo' ONLY in the configured environment variable " +
                "(default GH_TOKEN). Do NOT add delete_repo, admin:*, or workflow.");
        }

        HttpResponseMessage response;
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
            // Authorization carries the token only for this single request; it is never logged or persisted.
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.UserAgent.ParseAdd("Foundry.Core/1.0 (+https://foundry; token-scope-check)");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            response = await client.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Network/DNS/TLS failure  -  never surface the token, never throw out. Treat as transient/Unverifiable.
            logger.LogDebug(ex, "GitHub token scope check could not reach the API (transient).");
            return new GitHubTokenStatus(
                GitHubTokenClassification.Unverifiable, [], [],
                "Could not reach the GitHub API to verify token scopes (network/transient). Retry later. " +
                "The token must be a classic PAT scoped to 'repo' ONLY.");
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new GitHubTokenStatus(
                    GitHubTokenClassification.Invalid, [], [],
                    "GitHub rejected the token (401/403)  -  it is expired, revoked, or invalid. " +
                    "Issue a fresh classic PAT scoped to 'repo' ONLY.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new GitHubTokenStatus(
                    GitHubTokenClassification.Unverifiable, [], [],
                    $"The GitHub API returned an unexpected status ({(int)response.StatusCode})  -  could not verify scopes. " +
                    "The token must be a classic PAT scoped to 'repo' ONLY.");
            }

            var granted = ParseScopes(response);
            return Classify(granted, requirePrivate);
        }
    }

    /// <summary>Read and normalise the comma-separated <c>X-OAuth-Scopes</c> response header.</summary>
    private static string[] ParseScopes(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("X-OAuth-Scopes", out var values))
        {
            return [];
        }

        return string.Join(',', values)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Derive the verdict from the granted scopes. Over-scoped takes precedence (a dangerous scope is a hard
    /// reject regardless of the rest); then under-scoped (no <c>repo</c> when private is required); then the
    /// unverifiable case (no scopes reported  -  typical of a fine-grained PAT); otherwise Ok.
    /// </summary>
    private static GitHubTokenStatus Classify(string[] granted, bool requirePrivate)
    {
        var grantedSet = new HashSet<string>(granted, StringComparer.Ordinal);

        var offending = DangerousScopes
            .Where(grantedSet.Contains)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();

        if (offending.Length > 0)
        {
            return new GitHubTokenStatus(
                GitHubTokenClassification.OverScoped, granted, offending,
                "The token is OVER-SCOPED: it grants write power beyond create/update/push (" +
                string.Join(", ", offending) + "). Re-issue a classic PAT with the 'repo' scope ONLY  -  " +
                "remove delete_repo, admin:*, workflow and packages scopes. 'repo' alone permits create/update/push " +
                "but NOT deletion (deletion needs the separate delete_repo scope, which must stay off).");
        }

        if (granted.Length == 0)
        {
            // Fine-grained PATs (and some app tokens) don't report classic OAuth scopes in this header.
            return new GitHubTokenStatus(
                GitHubTokenClassification.Unverifiable, granted, [],
                "The token is valid but reports NO classic OAuth scopes (X-OAuth-Scopes is empty)  -  typical of a " +
                "fine-grained PAT. Scopes cannot be verified here. Prefer a CLASSIC PAT scoped to 'repo' ONLY for " +
                "least privilege. If you must use a fine-grained PAT, grant Contents: read/write + Administration: write  -  " +
                "but note Administration also permits deletion, so a classic 'repo' PAT is the least-privilege choice.");
        }

        var hasRepo = grantedSet.Contains(RequiredScope);
        if (!hasRepo)
        {
            var hasPublicOnly = grantedSet.Contains(PublicRepoScope);
            var detail = requirePrivate
                ? (hasPublicOnly
                    ? "it has 'public_repo' only, which cannot create or push PRIVATE repos."
                    : "it is missing the 'repo' scope needed to create and push the private coin repos.")
                : "it is missing the 'repo' scope.";
            return new GitHubTokenStatus(
                GitHubTokenClassification.UnderScoped, granted, [],
                "The token is UNDER-SCOPED: " + detail +
                " Re-issue a classic PAT with the 'repo' scope (required because the coin repos are private).");
        }

        return new GitHubTokenStatus(
            GitHubTokenClassification.Ok, granted, [],
            "Least-privilege: the token grants 'repo' (create/update/push on private repos) and nothing destructive. " +
            "This is the required, correct scope.");
    }
}
