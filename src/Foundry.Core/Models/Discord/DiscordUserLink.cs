using System.ComponentModel.DataAnnotations;

namespace Foundry.Core.Models.Discord;

/// <summary>
/// A 1:1 profile-extension row linking an ASP.NET Identity user to their Discord account, so the
/// notification system can grant the owner access to (and post into) their per-coin Discord channels.
///
/// This is a SEPARATE table keyed by <see cref="UserId"/> rather than columns on a custom
/// <c>IdentityUser</c> subclass  -  subclassing the user would re-key the whole Identity schema and force
/// a heavy migration. Keeping the link out-of-band means zero churn to the stock Identity tables.
///
/// The owner establishes this link via the OAuth2 "Connect Discord" flow (scopes <c>identify</c> +
/// <c>guilds.join</c>): we read their verified snowflake from <c>identify</c> and auto-join them to the
/// guild so a per-user channel permission overwrite actually makes the channel visible to them (an
/// overwrite for a non-member is silently inert  -  hence <see cref="GuildMember"/>).
/// </summary>
public class DiscordUserLink
{
    /// <summary>ASP.NET Identity user id (PK + FK->AspNetUsers.Id). One link row per user.</summary>
    [Key]
    [Required]
    [StringLength(450)]
    public string UserId { get; set; } = string.Empty;

    /// <summary>
    /// The user's Discord account id (a numeric "snowflake"), stored as a string to avoid any 64-bit
    /// rounding and because the Discord API treats ids as strings. Unique across links.
    /// </summary>
    [Required]
    [StringLength(32)]
    public string DiscordUserId { get; set; } = string.Empty;

    /// <summary>Cached Discord username (e.g. <c>name</c> / legacy <c>name#1234</c>) for admin display only.</summary>
    [StringLength(64)]
    public string? DiscordUsername { get; set; }

    /// <summary>When the link was established (most recent connect).</summary>
    public DateTime LinkedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// True once we have confirmed/forced the user into the guild (via the OAuth <c>guilds.join</c> grant).
    /// A per-user channel permission overwrite only makes a channel VISIBLE to a guild member, so this gates
    /// whether "grant access" actually does anything; surfaced in the profile UI as a fallback prompt to join.
    /// </summary>
    public bool GuildMember { get; set; }
}
