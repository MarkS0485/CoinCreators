using Foundry.Core.Services.Github;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// The admin GitHub page: the provisioning feature's configuration + token health, and the list of
/// repos provisioned for finished builds. The PAT value is NEVER carried here  -  only the env var
/// NAME and the validator's verdict (classification + public scope names).
/// </summary>
public sealed record GithubViewModel(
    GithubConfigVm Config,
    GitHubTokenStatus? Token,
    IReadOnlyList<GithubRepoRow> Repos);

/// <summary>
/// Read-only snapshot of <see cref="GitHubOptions"/> for display. Mirrors the option fields the
/// provisioner actually uses; <see cref="TokenEnvVar"/> is the variable NAME, never its value.
/// </summary>
public sealed record GithubConfigVm(
    bool Enabled,
    string Org,
    bool Private,
    string Visibility,
    bool IncludeDemo,
    bool IsConfigured,
    string TokenEnvVar,
    bool TokenPresent,
    int CommandTimeoutSeconds);

/// <summary>
/// One provisioned (or expected) coin repo. <see cref="RepoUrl"/> is the recorded URL when the
/// provisioner stored one on the entity; otherwise it is reconstructed from
/// <c>{org}/{ordernumber}-{coinname}</c> and <see cref="IsExpected"/> is true (mark as "expected").
/// </summary>
public sealed record GithubRepoRow(
    int CoinRequestId,
    string? OrderNumber,
    string CoinName,
    string Ticker,
    string RepoName,
    string? RepoUrl,
    bool IsExpected,
    bool AccessGranted,
    string OriginalBranch,
    string ChangelogBranch,
    string OwnerEmail,
    DateTime? BuildFinishedUtc);
