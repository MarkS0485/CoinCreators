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
    /// <summary>A whole-number field, rendered as a <c>number</c> input; persisted verbatim as text.</summary>
    Int,
    /// <summary>A decimal field, rendered as a <c>number</c> input (any step); persisted verbatim as text.</summary>
    Decimal,
    /// <summary>
    /// A newline-separated list, rendered as a <c>&lt;textarea&gt;</c>. The config provider explodes a value
    /// containing newlines into an indexed array (<c>{Key}:0</c>, <c>{Key}:1</c>, ...), so this binds onto a
    /// <c>string[]</c> options member (e.g. <c>Admin:Emails</c>, the payment address pools).
    /// </summary>
    MultilineList,
    /// <summary>
    /// A single JSON blob for a nested section, rendered as a <c>&lt;textarea&gt;</c>. The config provider
    /// flattens a stored object/array into <c>{Key}:child[:...]</c> paths, so this binds onto a nested options
    /// sub-tree. Validated as parseable JSON on save.
    /// </summary>
    Json,
}

/// <summary>
/// One editable setting in the operator UI: its config key, label, group, secret flag and field kind.
/// <paramref name="Choices"/> is used only when <paramref name="Kind"/> is <see cref="SettingKind.Select"/>;
/// <paramref name="HelpText"/> is optional inline/wizard guidance shown under the field.
/// </summary>
public sealed record SettingDefinition(
    string Key,
    string Label,
    string Group,
    bool IsSecret,
    string? Placeholder = null,
    SettingKind Kind = SettingKind.Text,
    IReadOnlyList<string>? Choices = null,
    string? HelpText = null);

/// <summary>
/// The single source of truth for the operator-editable settings: the keys the <c>/Admin/Settings</c>
/// page exposes, the keys the first-run setup wizard writes, the keys <c>SettingsSeeder</c> seeds from
/// config/env, and the keys the overlays read. Keep this in lockstep with the bound options classes
/// (<c>BusinessOptions</c>, <c>PaymentsOptions</c>, <c>DiscordOptions</c>, <c>SlackOptions</c>,
/// <c>HyperstackOptions</c>, <c>EmailSettings</c>, <c>GitHubOptions</c>, ...) and the two DB overlays.
/// </summary>
public static class SettingsCatalog
{
    public const string GroupBusiness = "Business";
    public const string GroupAdmin = "Admin";
    public const string GroupEmail = "Email";
    public const string GroupPayments = "Payments";
    public const string GroupGitHub = "GitHub";
    public const string GroupDiscord = "Discord";
    public const string GroupSlack = "Slack";
    public const string GroupCloud = "Cloud (Hyperstack)";
    public const string GroupNotifications = "Notifications";
    public const string GroupFeatures = "Features";
    public const string GroupInfra = "Advanced / Infrastructure";

    public static readonly IReadOnlyList<SettingDefinition> Definitions =
    [
        // --- Business identity (invoices, receipts, Contact-form destination) ---
        new("Business:Name",    "Trading name",  GroupBusiness, IsSecret: false, "CoinCreators"),
        new("Business:Email",   "Contact email", GroupBusiness, IsSecret: false, "support@example.com",
            HelpText: "Where the Contact form delivers and what appears on document footers."),
        new("Business:Url",     "Website URL",   GroupBusiness, IsSecret: false, "https://example.com"),
        new("Business:Tagline", "Tagline",       GroupBusiness, IsSecret: false, "Bespoke cryptocurrency builds"),

        // --- Admin allowlist (one operator email per line) ---
        new("Admin:Emails", "Admin operator emails", GroupAdmin, IsSecret: false,
            Kind: SettingKind.MultilineList,
            HelpText: "One email address per line. A registered account whose email is listed here is granted the Admin role on the next startup."),

        // --- Email (SMTP sender) ---
        new("Email:Host",        "SMTP host",        GroupEmail, IsSecret: false, "smtp.protonmail.ch"),
        new("Email:Port",        "SMTP port",        GroupEmail, IsSecret: false, "587", Kind: SettingKind.Int),
        new("Email:FromAddress", "From address",     GroupEmail, IsSecret: false, "noreply@example.com"),
        new("Email:FromName",    "From name",        GroupEmail, IsSecret: false, "CoinGen"),
        new("Email:Username",    "SMTP username",    GroupEmail, IsSecret: false),
        new("Email:Password",    "SMTP token / password", GroupEmail, IsSecret: true),
        new("Email:UseStartTls", "Use StartTLS (port 587)", GroupEmail, IsSecret: false, Kind: SettingKind.Bool),
        new("Email:LogOnly",     "Log only (do not send)", GroupEmail, IsSecret: false, Kind: SettingKind.Bool,
            HelpText: "When on, confirmation/reset/contact emails are logged instead of sent. Turn off for go-live once a real SMTP token is set."),

        // --- Payments (receive-only multi-coin pools) ---
        new("Payments:Bitcoin:Enabled",   "Offer Bitcoin (BTC)",  GroupPayments, IsSecret: false, Kind: SettingKind.Bool),
        new("Payments:Bitcoin:Addresses", "Bitcoin receive addresses", GroupPayments, IsSecret: false,
            Kind: SettingKind.MultilineList,
            HelpText: "One PUBLIC bc1... receive address per line. The app only WATCHES these  -  never paste a private key."),
        new("Payments:Litecoin:Enabled",   "Offer Litecoin (LTC)", GroupPayments, IsSecret: false, Kind: SettingKind.Bool),
        new("Payments:Litecoin:Addresses", "Litecoin receive addresses", GroupPayments, IsSecret: false,
            Kind: SettingKind.MultilineList,
            HelpText: "One PUBLIC ltc1... receive address per line. The app only WATCHES these  -  never paste a private key."),
        new("Payments:PaymentWindowMinutes", "Payment window (minutes)", GroupPayments, IsSecret: false, "30", Kind: SettingKind.Int),
        new("Payments:MinConfirmations",     "Confirmations to credit",  GroupPayments, IsSecret: false, "0",  Kind: SettingKind.Int,
            HelpText: "0 credits at mempool/0-conf; raise for slower-but-safer settlement."),
        new("Payments:UnderpaymentToleranceSatoshis", "Underpayment tolerance (sats)", GroupPayments, IsSecret: false, "2000", Kind: SettingKind.Int,
            HelpText: "Accept a deposit up to this many smallest-units short of the exact amount  -  exchange withdrawals often shave a few. The larger of this and the % below applies. 0 = exact."),
        new("Payments:UnderpaymentTolerancePercent", "Underpayment tolerance (%)", GroupPayments, IsSecret: false, "1", Kind: SettingKind.Int,
            HelpText: "Also accept a deposit up to this percent short of the expected amount (whole percent). The more generous of sats/percent wins. 0 = require exact amount."),

        // --- GitHub repo provisioning ---
        new("GitHub:Enabled",    "GitHub provisioning enabled", GroupGitHub, IsSecret: false, Kind: SettingKind.Bool),
        new("GitHub:Org",        "Org / owner",      GroupGitHub, IsSecret: false, "REPLACE_WITH_ORG"),
        new("GitHub:Visibility", "Customer collaborator permission", GroupGitHub, IsSecret: false, "pull",
            Kind: SettingKind.Select, Choices: ["pull", "triage", "push", "maintain", "admin"]),
        // Optional encrypted PAT override. When unset, the live GH_TOKEN env var is used (never moved into the DB).
        new("GitHub:Token",      "PAT override (optional  -  leave blank to use the GH_TOKEN env var)", GroupGitHub, IsSecret: true,
            HelpText: "A classic PAT with the repo scope ONLY (least privilege). Leave blank to keep using the GH_TOKEN environment variable."),

        // --- Discord (user-facing per-order channels + ops mirror) ---
        new("Discord:Enabled",      "Discord enabled",   GroupDiscord, IsSecret: false, Kind: SettingKind.Bool),
        new("Discord:ClientId",     "OAuth client id",   GroupDiscord, IsSecret: false,
            HelpText: "Public OAuth application id used for the Connect-Discord flow."),
        new("Discord:GuildId",      "Guild (server) id", GroupDiscord, IsSecret: false),
        new("Discord:RedirectUri",  "OAuth redirect URI", GroupDiscord, IsSecret: false, "https://example.com/discord/callback",
            HelpText: "Must EXACTLY match a redirect registered in the Discord developer portal."),
        new("Discord:BotToken",     "Bot token",         GroupDiscord, IsSecret: true,
            HelpText: "Leave blank to use the DISCORD_BOT_TOKEN environment variable."),
        new("Discord:ClientSecret", "OAuth client secret", GroupDiscord, IsSecret: true,
            HelpText: "Leave blank to use the DISCORD_CLIENT_SECRET environment variable."),
        new("Discord:InviteChannelId", "Invite channel id", GroupDiscord, IsSecret: false),
        new("Discord:CategoryId",      "Per-coin category id", GroupDiscord, IsSecret: false),
        new("Discord:OpsCategoryId",   "Ops category id",      GroupDiscord, IsSecret: false),
        new("Discord:DevRoleName",     "Dev/staff role name",  GroupDiscord, IsSecret: false, "CoinCreatorsDev"),
        new("Discord:StaffRoleId",     "Extra staff role id (optional)", GroupDiscord, IsSecret: false),

        // --- Slack (ops/forge error channels) ---
        new("Slack:Enabled", "Slack enabled", GroupSlack, IsSecret: false, Kind: SettingKind.Bool),
        new("Slack:Token",   "Slack Web API token", GroupSlack, IsSecret: true,
            HelpText: "Leave blank to use the SLACK_TOKEN environment variable."),
        new("Slack:ForgeChannel",   "Forge errors channel",   GroupSlack, IsSecret: false, "forge-errors"),
        new("Slack:StackChannel",   "Stack errors channel",   GroupSlack, IsSecret: false, "stack-errors"),
        new("Slack:SystemsChannel", "Systems monitor channel", GroupSlack, IsSecret: false, "systems-monitor"),
        new("Slack:ServerChannel",  "Server firehose channel", GroupSlack, IsSecret: false, "server-messages"),

        // --- Cloud build farm (Hyperstack). The tier matrix stays in appsettings  -  only the two knobs here. ---
        new("Hyperstack:Enabled", "Cloud build farm enabled", GroupCloud, IsSecret: false, Kind: SettingKind.Bool),
        new("Hyperstack:ApiKey",  "Hyperstack API key", GroupCloud, IsSecret: true,
            HelpText: "Leave blank to use the HYPERSTACK_API_KEY environment variable."),

        // --- Notifications (ops emission policy) ---
        new("Notifications:Mode", "Ops notification mode", GroupNotifications, IsSecret: false, "ErrorsOnly",
            Kind: SettingKind.Select, Choices: ["ErrorsOnly", "Firehose"],
            HelpText: "ErrorsOnly keeps ops channels to errors + a small success allowlist; Firehose also sends all ops chatter."),

        // --- Feature toggles + artifact signing key ---
        new("Compile:Enabled",     "Wallet compilation",   GroupFeatures, IsSecret: false, Kind: SettingKind.Bool),
        new("CoinUpdate:Enabled",  "Scheduled coin updates", GroupFeatures, IsSecret: false, Kind: SettingKind.Bool),
        new("AutoScaling:Enabled", "Cloud autoscaling",    GroupFeatures, IsSecret: false, Kind: SettingKind.Bool),
        new("Reaper:Enabled",      "Fleet reaper / cost guard", GroupFeatures, IsSecret: false, Kind: SettingKind.Bool),
        new("Backfill:Enabled",    "Opportunistic backfill", GroupFeatures, IsSecret: false, Kind: SettingKind.Bool),
        new("Planner:Enabled",     "Day-ahead planner",    GroupFeatures, IsSecret: false, Kind: SettingKind.Bool),
        new("Maintenance:Enabled", "Maintenance fallback guard", GroupFeatures, IsSecret: false, Kind: SettingKind.Bool),
        new("Artifacts:SigningKey", "Artifact signing key", GroupFeatures, IsSecret: true,
            HelpText: "Leave blank to use the FORGE_ARTIFACT_SIGNING_KEY environment variable."),

        // --- Advanced / Infrastructure: whole sections edited as one JSON blob. The DB overlay flattens
        //     each blob back into config paths, so these bind exactly like the old appsettings sections.
        //     IMPORTANT: a blob must NOT contain a key that is also a scalar leaf above (e.g. *:Enabled,
        //     Payments:PaymentWindowMinutes, the secret keys) or the two rows collide in the overlay. ---
        new("BuildEngine", "Build engine + base trees (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Whole BuildEngine section incl. the BaseTrees clone matrix. Relative paths resolve against the content root."),
        new("Hyperstack", "Cloud build-farm topology (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Tier matrix, region defaults, fallback prices, budget caps. Excludes the Enabled toggle (above) and the API key (a secret)."),
        new("WhiteLabel", "Reseller tiers + HMAC (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json),
        new("Pricing", "Live rate sources (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json),
        new("Payments", "Payment topology  -  pools + explorers (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "PollIntervalSeconds, FreshTxGraceSeconds and per-coin pools/explorers. Excludes the payment window, confirmations and addresses (edited above)."),
        new("Compile", "Wallet compile / SSH box (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Excludes the Enabled toggle (above)."),
        new("CoinUpdate", "Scheduled-update tuning (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Excludes the Enabled toggle (above)."),
        new("AutoScaling", "Autoscaling tuning (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Excludes the Enabled toggle (above)."),
        new("Reaper", "Reaper / cost-guard tuning (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Excludes the Enabled toggle (above)."),
        new("Backfill", "Backfill tuning (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Excludes the Enabled toggle (above)."),
        new("Planner", "Day-ahead planner tuning (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Excludes the Enabled toggle (above)."),
        new("Maintenance", "Maintenance-guard tuning (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Excludes the Enabled toggle (above)."),
        new("Artifacts", "Artifact serving (JSON)", GroupInfra, IsSecret: false, Kind: SettingKind.Json,
            HelpText: "Directory, signing-key env-var name and TTL. Excludes the signing key itself (a secret)."),
    ];

    /// <summary>The set of keys flagged as secrets (excluded from plaintext config; resolved via ISecretResolver).</summary>
    private static readonly HashSet<string> SecretKeys =
        Definitions.Where(d => d.IsSecret).Select(d => d.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The keys seeded from config/env on first run. Excludes secrets that stay env-resolved unless the
    /// operator explicitly sets an encrypted override in the UI (the live token never moves into the DB).</summary>
    public static readonly IReadOnlyList<string> SeedKeys =
        Definitions
            .Where(d => d.Key != "GitHub:Token" && d.Key != "Discord:BotToken" && d.Key != "Discord:ClientSecret"
                     && d.Key != "Slack:Token" && d.Key != "Hyperstack:ApiKey" && d.Key != "Artifacts:SigningKey")
            .Select(d => d.Key)
            .ToList();

    /// <summary>Lookup: which seed keys are secrets (so the seeder protects them at rest).</summary>
    public static bool IsSecretKey(string key) => SecretKeys.Contains(key);
}
