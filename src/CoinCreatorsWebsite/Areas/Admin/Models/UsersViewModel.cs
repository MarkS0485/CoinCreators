namespace CoinCreatorsWebsite.Areas.Admin.Models;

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
    int OrderCount,
    int PaidOrderCount,
    long TotalSpentSatoshis,
    bool IsSelf);
