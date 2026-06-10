namespace Foundry.Core.Services.Settings;

/// <summary>One editable setting in the operator UI: its config key, label, group, and secret flag.</summary>
public sealed record SettingDefinition(string Key, string Label, string Group, bool IsSecret, string? Placeholder = null);

/// <summary>
/// The single source of truth for the operator-editable settings: the keys the <c>/Admin/Settings</c>
/// page exposes, the keys <c>SettingsSeeder</c> seeds from config/env, and the keys the overlays read.
/// Keep this in lockstep with <c>EmailSettings</c> / <c>GitHubOptions</c> and the two DB overlays.
/// </summary>
public static class SettingsCatalog
{
    public const string GroupEmail = "Email";
    public const string GroupGitHub = "GitHub";

    public static readonly IReadOnlyList<SettingDefinition> Definitions =
    [
        // --- Email (SMTP sender) ---
        new("Email:Host",        "SMTP host",        GroupEmail, IsSecret: false, "smtp.protonmail.ch"),
        new("Email:Port",        "SMTP port",        GroupEmail, IsSecret: false, "587"),
        new("Email:FromAddress", "From address",     GroupEmail, IsSecret: false, "noreply@example.com"),
        new("Email:FromName",    "From name",        GroupEmail, IsSecret: false, "CoinGen"),
        new("Email:Username",    "SMTP username",    GroupEmail, IsSecret: false),
        new("Email:Password",    "SMTP token / password", GroupEmail, IsSecret: true),
        new("Email:UseStartTls", "Use StartTLS (port 587)", GroupEmail, IsSecret: false),

        // --- GitHub repo provisioning ---
        new("GitHub:Enabled",    "GitHub provisioning enabled", GroupGitHub, IsSecret: false),
        new("GitHub:Org",        "Org / owner",      GroupGitHub, IsSecret: false, "REPLACE_WITH_ORG"),
        new("GitHub:Visibility", "Customer collaborator permission", GroupGitHub, IsSecret: false, "pull"),
        // Optional encrypted PAT override. When unset, the live GH_TOKEN env var is used (never moved into the DB).
        new("GitHub:Token",      "PAT override (optional — leave blank to use the GH_TOKEN env var)", GroupGitHub, IsSecret: true),
    ];

    /// <summary>The keys seeded from config/env on first run. Excludes <c>GitHub:Token</c>: the live token
    /// stays env-resolved unless the operator explicitly sets an encrypted override in the UI.</summary>
    public static readonly IReadOnlyList<string> SeedKeys =
        Definitions
            .Where(d => d.Key != "GitHub:Token")
            .Select(d => d.Key)
            .ToList();

    /// <summary>Lookup: which seed keys are secrets (so the seeder protects them at rest).</summary>
    public static bool IsSecretKey(string key) =>
        Definitions.FirstOrDefault(d => d.Key == key)?.IsSecret ?? false;
}
