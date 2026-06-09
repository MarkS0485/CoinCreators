namespace CoinCreatorsWebsite.Areas.Admin.Services;

/// <summary>
/// Strongly-typed configuration for the admin allowlist. Bound from the <c>Admin</c>
/// section of configuration. The operator lists the email addresses that should be
/// granted the <c>Admin</c> role; <see cref="AdminSeeder"/> reconciles this on startup.
/// </summary>
public sealed class AdminOptions
{
    public const string SectionName = "Admin";

    /// <summary>The name of the role granted to allow-listed operators.</summary>
    public const string RoleName = "Admin";

    /// <summary>Email addresses (case-insensitive) that should hold the Admin role.</summary>
    public string[] Emails { get; set; } = [];
}
