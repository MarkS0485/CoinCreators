namespace Foundry.Core.Services.Github;

/// <summary>
/// Bound from the <c>GitHub</c> config section. Controls the post-build GitHub repo automation:
/// for a successful PAID build, create a PRIVATE repo in the operator's org named
/// <c>{OrderNumber}-{CoinName}</c>, push the generated source on the <c>original-coinbase</c> and
/// <c>changelog</c> branches, and grant the customer access when their GitHub username is known.
///
/// DISABLED BY DEFAULT (<see cref="Enabled"/> = false) and config-gated throughout: with no org or
/// token, the step no-ops with a clear log line  -  it never blocks or fails the build. Auth uses the
/// <c>gh</c> CLI + <c>git</c>, reading the token from the environment variable named by
/// <see cref="TokenEnvVar"/> (default <c>GH_TOKEN</c>)  -  the secret is NEVER stored in config.
/// </summary>
public sealed class GitHubOptions
{
    public const string SectionName = "GitHub";

    /// <summary>Master switch. Default <c>false</c>  -  the provisioning step no-ops cleanly until an operator turns it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The GitHub org (or user) that owns the created repos  -  Mark stores coins in his org. Placeholder
    /// <c>REPLACE_WITH_ORG</c> by default; while it is the placeholder the step treats itself as unconfigured.
    /// </summary>
    public string Org { get; set; } = "REPLACE_WITH_ORG";

    /// <summary>Create repos as private. Default <c>true</c> (customer coin source is not public).</summary>
    public bool Private { get; set; } = true;

    /// <summary>
    /// Name of the environment variable holding the GitHub PAT used by <c>gh</c> / <c>git</c>
    /// (default <c>GH_TOKEN</c>). The token itself is never read from config.
    ///
    /// REQUIRED SCOPE (least privilege): a CLASSIC PAT with the <c>repo</c> scope ONLY. That is exactly
    /// enough to create, update and push the private <c>{USERNAME}-{COINNAME}</c> coin repos  -  and nothing
    /// destructive: classic <c>repo</c> does NOT permit repo deletion (that needs the separate
    /// <c>delete_repo</c> scope, which must NOT be granted). Do NOT add <c>delete_repo</c>, any <c>admin:*</c>
    /// scope, <c>workflow</c>, or the packages/user/gist scopes  -  the startup check and the admin dashboard
    /// flag such a token as OVER-SCOPED. A fine-grained PAT cannot be scope-verified here (its scopes are not
    /// reported by the API), so a classic <c>repo</c> PAT is preferred; the fine-grained equivalent is
    /// Contents: read/write + Administration: write, but Administration also permits deletion.
    /// </summary>
    public string TokenEnvVar { get; set; } = "GH_TOKEN";

    /// <summary>
    /// Collaborator permission to grant the customer on their repo (GitHub API values:
    /// <c>pull</c>, <c>triage</c>, <c>push</c>, <c>maintain</c>, <c>admin</c>). Default <c>pull</c>
    /// (read-only): they can clone / pull the source and patch sets, not push.
    /// </summary>
    public string Visibility { get; set; } = "pull";

    /// <summary>
    /// Also provision Demo (free) builds. Default <c>false</c>  -  only PAID builds get a repo
    /// unless an operator opts in.
    /// </summary>
    public bool IncludeDemo { get; set; }

    /// <summary>How long each <c>gh</c>/<c>git</c> sub-process may run before being killed. Default 5 min.</summary>
    public int CommandTimeoutSeconds { get; set; } = 300;

    /// <summary>True when the org is real (not the placeholder) and a token env var name is set.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Org)
        && !Org.Equals("REPLACE_WITH_ORG", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(TokenEnvVar);
}
