using System.ComponentModel.DataAnnotations;

namespace Foundry.Core.Models.Setup;

/// <summary>Step 2  -  the first Admin account the wizard creates and signs in.</summary>
public sealed class SetupAdminModel
{
    [Required, EmailAddress]
    [Display(Name = "Email")]
    public string? Email { get; set; }

    [Required, DataType(DataType.Password)]
    [StringLength(100, MinimumLength = 6, ErrorMessage = "The password must be at least {2} characters.")]
    [Display(Name = "Password")]
    public string? Password { get; set; }

    [Required, DataType(DataType.Password)]
    [Display(Name = "Confirm password")]
    public string? ConfirmPassword { get; set; }
}

/// <summary>Step 3  -  business identity (invoices, receipts, Contact-form destination).</summary>
public sealed class SetupBusinessModel
{
    [Required]
    [Display(Name = "Trading name")]
    public string? Name { get; set; }

    [Required, EmailAddress]
    [Display(Name = "Contact email")]
    public string? Email { get; set; }

    [Url]
    [Display(Name = "Website URL")]
    public string? Url { get; set; }

    [Display(Name = "Tagline")]
    public string? Tagline { get; set; }
}

/// <summary>Step 4  -  SMTP sender. The password is a secret; "skip" keeps LogOnly.</summary>
public sealed class SetupEmailModel
{
    [Display(Name = "SMTP host")]
    public string? Host { get; set; }

    [Display(Name = "SMTP port")]
    public int Port { get; set; } = 587;

    [EmailAddress]
    [Display(Name = "From address")]
    public string? FromAddress { get; set; }

    [Display(Name = "From name")]
    public string? FromName { get; set; }

    [Display(Name = "SMTP username")]
    public string? Username { get; set; }

    [DataType(DataType.Password)]
    [Display(Name = "SMTP token / password")]
    public string? Password { get; set; }

    [Display(Name = "Use StartTLS (port 587)")]
    public bool UseStartTls { get; set; } = true;

    [Display(Name = "Log only (do not send)")]
    public bool LogOnly { get; set; }
}

/// <summary>Step 5  -  the public receive-address pools (newline-separated, validated on save).</summary>
public sealed class SetupPaymentsModel
{
    [Display(Name = "Bitcoin receive addresses")]
    public string? BitcoinAddresses { get; set; }

    [Display(Name = "Litecoin receive addresses")]
    public string? LitecoinAddresses { get; set; }
}

/// <summary>Step 6  -  optional integrations. Each card is saved independently (the posted <c>card</c> selects it).</summary>
public sealed class SetupIntegrationsModel
{
    // GitHub
    [Display(Name = "GitHub org / owner")]
    public string? GitHubOrg { get; set; }

    [DataType(DataType.Password)]
    [Display(Name = "GitHub PAT")]
    public string? GitHubToken { get; set; }

    public bool GitHubHasToken { get; set; }

    // Discord
    [Display(Name = "Enable Discord")]
    public bool DiscordEnabled { get; set; }

    [Display(Name = "Client id")]
    public string? DiscordClientId { get; set; }

    [Display(Name = "Guild id")]
    public string? DiscordGuildId { get; set; }

    [Display(Name = "Redirect URI")]
    public string? DiscordRedirectUri { get; set; }

    [DataType(DataType.Password)]
    [Display(Name = "Bot token")]
    public string? DiscordBotToken { get; set; }

    [DataType(DataType.Password)]
    [Display(Name = "OAuth client secret")]
    public string? DiscordClientSecret { get; set; }

    // Slack
    [Display(Name = "Enable Slack")]
    public bool SlackEnabled { get; set; }

    [DataType(DataType.Password)]
    [Display(Name = "Slack token")]
    public string? SlackToken { get; set; }

    public bool SlackTest { get; set; }

    // Hyperstack
    [Display(Name = "Enable cloud build farm")]
    public bool HyperstackEnabled { get; set; }

    [DataType(DataType.Password)]
    [Display(Name = "Hyperstack API key")]
    public string? HyperstackApiKey { get; set; }
}

/// <summary>Step 7  -  the platform feature toggles.</summary>
public sealed class SetupFeaturesModel
{
    [Display(Name = "GitHub repo provisioning")]
    public bool GitHub { get; set; }

    [Display(Name = "Wallet compilation")]
    public bool Compile { get; set; }

    [Display(Name = "Scheduled coin updates")]
    public bool CoinUpdate { get; set; }

    [Display(Name = "Cloud autoscaling")]
    public bool AutoScaling { get; set; }

    [Display(Name = "Fleet reaper / cost guard")]
    public bool Reaper { get; set; }

    [Display(Name = "Opportunistic backfill")]
    public bool Backfill { get; set; }

    [Display(Name = "Day-ahead planner")]
    public bool Planner { get; set; }

    [Display(Name = "Maintenance fallback guard")]
    public bool Maintenance { get; set; }
}
