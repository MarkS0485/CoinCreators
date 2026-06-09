using CoinCreatorsWebsite.Models.WhiteLabel;

namespace CoinCreatorsWebsite.Areas.Admin.Models;

/// <summary>One row on the admin Resellers list: the user + their (optional) reseller account.</summary>
public sealed record ResellerRow(
    string UserId,
    string Email,
    bool IsWhitelabel,
    int? ResellerId,
    string BusinessName,
    string ApiKeyId,
    int DiscountPercent,
    int TokenBalance,
    DateTime? LastSeenUtc);

/// <summary>The admin Resellers index: white-label accounts + candidate users to flag.</summary>
public sealed class ResellersIndexViewModel
{
    /// <summary>Existing reseller (white-label) accounts, active or deactivated.</summary>
    public IReadOnlyList<ResellerRow> Resellers { get; set; } = [];

    /// <summary>Registered users not yet flagged Whitelabel (candidates to mark).</summary>
    public IReadOnlyList<(string UserId, string Email)> Candidates { get; set; } = [];
}

/// <summary>The admin reseller detail page: account + ledger + their builds.</summary>
public sealed class ResellerDetailViewModel
{
    public required Reseller Reseller { get; init; }
    public string Email { get; init; } = string.Empty;
    public IReadOnlyList<CreditLedgerEntry> Ledger { get; init; } = [];
    public int BuildCount { get; init; }

    /// <summary>A freshly-issued secret to show ONCE (carried via TempData after mark/rotate).</summary>
    public string? NewSecret { get; init; }
    public string? NewKeyId { get; init; }
}
