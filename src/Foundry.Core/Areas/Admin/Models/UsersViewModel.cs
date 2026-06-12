namespace Foundry.Core.Areas.Admin.Models;

/// <summary>Registered users with their order/spend rollups and admin status.</summary>
public sealed class UsersViewModel
{
    public IReadOnlyList<UserRow> Users { get; set; } = [];
}

public sealed record UserRow(
    string Id,
    string Email,
    bool EmailConfirmed,
    bool IsAdmin,
    bool IsBanned,
    int OrderCount,
    int PaidOrderCount,
    long TotalSpentSatoshis,
    bool IsSelf);

/// <summary>One coin-request order shown in a user's detail page.</summary>
public sealed record UserOrderRow(
    int Id,
    string Name,
    string Ticker,
    string Status,
    DateTime CreatedUtc);

/// <summary>Per-user moderation surface: identity, state, lockout, orders &amp; spend.</summary>
public sealed class UserDetailsViewModel
{
    public required string Id { get; init; }
    public required string Email { get; init; }

    public bool EmailConfirmed { get; init; }
    public bool IsAdmin { get; init; }
    public bool IsBanned { get; init; }
    public bool IsSelf { get; init; }

    /// <summary>Whether Identity lockout is enabled for this user at all.</summary>
    public bool LockoutEnabled { get; init; }

    /// <summary>The current lockout end, if any (a ban sets this to the far future).</summary>
    public DateTimeOffset? LockoutEnd { get; init; }

    /// <summary>Count of failed access attempts Identity has recorded.</summary>
    public int AccessFailedCount { get; init; }

    public int OrderCount { get; init; }
    public int PaidOrderCount { get; init; }
    public long TotalSpentSatoshis { get; init; }
    public int TicketCount { get; init; }

    public IReadOnlyList<UserOrderRow> Orders { get; init; } = [];
}
