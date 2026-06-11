namespace Foundry.Core.Services.Settings;

/// <summary>How a setting is rendered/edited in the operator UI.</summary>
public enum SettingKind
{
    /// <summary>Free text (or password when <see cref="SettingDefinition.IsSecret"/>).</summary>
    Text,
    /// <summary>An on/off toggle backed by a <c>bool</c> (stored as <c>"true"</c>/<c>"false"</c>).</summary>
    Bool,
    /// <summary>A fixed-choice dropdown; the allowed values live in <see cref="SettingDefinition.Choices"/>.</summary>
    Select,
}

/// <summary>
/// One editable setting in the operator UI: its config key, label, group, secret flag and field kind.
/// <paramref name="Choices"/> is used only when <paramref name="Kind"/> is <see cref="SettingKind.Select"/>.
/// </summary>
public sealed record SettingDefinition(
    string Key,
    string Label,
    string Group,
    bool IsSecret,
    string? Placeholder = null,
    SettingKind Kind = SettingKind.Text,
    IReadOnlyList<string>? Choices = null);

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
        new("Email:UseStartTls", "Use StartTLS (port 587)", GroupEmail, IsSecret: false, Kind: SettingKind.Bool),

        // --- GitHub repo provisioning ---
        new("GitHub:Enabled",    "GitHub provisioning enabled", GroupGitHub, IsSecret: false, Kind: SettingKind.Bool),
        new("GitHub:Org",        "Org / owner",      GroupGitHub, IsSecret: false, "REPLACE_WITH_ORG"),
        new("GitHub:Visibility", "Customer collaborator permission", GroupGitHub, IsSecret: false, "pull",
            Kind: SettingKind.Select, Choices: ["pull", "triage", "push", "maintain", "admin"]),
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
