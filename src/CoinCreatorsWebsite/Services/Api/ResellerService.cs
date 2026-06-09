using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models.WhiteLabel;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Services.Api;

/// <summary>The plaintext credentials surfaced exactly ONCE when a key is issued or rotated.</summary>
public sealed record IssuedCredentials(string ApiKeyId, string ApiSecret);

/// <summary>
/// Central white-label management: mark/unmark an account Whitelabel (issuing/rotating HMAC
/// credentials + assigning the <c>Whitelabel</c> role), adjust the build-token balance with an
/// auditable ledger entry, and grant tokens on a paid credit-pack order (idempotent). The single
/// writer of <see cref="Reseller.TokenBalance"/> + <see cref="CreditLedgerEntry"/>.
/// </summary>
public sealed class ResellerService(
    AppDbContext db,
    ResellerSecretProtector protector,
    RoleManager<IdentityRole> roleManager,
    UserManager<IdentityUser> userManager,
    ILogger<ResellerService> logger)
{
    /// <summary>The Identity role granted to a user with an active Whitelabel account.</summary>
    public const string Role = "Whitelabel";

    /// <summary>The active reseller for a user id, or null.</summary>
    public Task<Reseller?> GetByUserAsync(string userId, CancellationToken ct = default)
        => db.Resellers.FirstOrDefaultAsync(r => r.OwnerUserId == userId && r.Active, ct);

    /// <summary>Any reseller row (active or not) for a user id.</summary>
    public Task<Reseller?> GetAnyByUserAsync(string userId, CancellationToken ct = default)
        => db.Resellers.FirstOrDefaultAsync(r => r.OwnerUserId == userId, ct);

    /// <summary>
    /// Marks a user as Whitelabel: creates (or reactivates) their <see cref="Reseller"/>, issues a
    /// fresh API key id + secret (the secret is returned ONCE), seeds the default discount, and
    /// grants the <c>Whitelabel</c> role. Idempotent for an already-active account (re-issues a key).
    /// </summary>
    public async Task<IssuedCredentials> MarkWhitelabelAsync(
        IdentityUser user, string businessName, int defaultDiscountPercent, CancellationToken ct = default)
    {
        await EnsureRoleExistsAsync();

        var reseller = await GetAnyByUserAsync(user.Id, ct);
        var creds = NewCredentials();

        if (reseller is null)
        {
            reseller = new Reseller
            {
                OwnerUserId = user.Id,
                BusinessName = string.IsNullOrWhiteSpace(businessName) ? (user.Email ?? "Reseller") : businessName,
                ApiKeyId = creds.ApiKeyId,
                ApiSecretProtected = protector.Protect(creds.ApiSecret),
                DiscountPercent = defaultDiscountPercent,
                TokenBalance = 0,
                Active = true,
                CreatedUtc = DateTime.UtcNow,
            };
            db.Resellers.Add(reseller);
        }
        else
        {
            reseller.Active = true;
            reseller.ApiKeyId = creds.ApiKeyId;
            reseller.ApiSecretProtected = protector.Protect(creds.ApiSecret);
            if (!string.IsNullOrWhiteSpace(businessName))
            {
                reseller.BusinessName = businessName;
            }
        }

        await db.SaveChangesAsync(ct);

        if (!await userManager.IsInRoleAsync(user, Role))
        {
            await userManager.AddToRoleAsync(user, Role);
        }

        logger.LogInformation("Marked user {UserId} Whitelabel (reseller {ResellerId}, key {KeyId})",
            user.Id, reseller.Id, reseller.ApiKeyId);

        return creds;
    }

    /// <summary>Unmarks a user: deactivates the reseller (key stops authenticating) and removes the role.</summary>
    public async Task UnmarkWhitelabelAsync(IdentityUser user, CancellationToken ct = default)
    {
        var reseller = await GetAnyByUserAsync(user.Id, ct);
        if (reseller is not null && reseller.Active)
        {
            reseller.Active = false;
            await db.SaveChangesAsync(ct);
        }

        if (await userManager.IsInRoleAsync(user, Role))
        {
            await userManager.RemoveFromRoleAsync(user, Role);
        }

        logger.LogInformation("Unmarked user {UserId} Whitelabel", user.Id);
    }

    /// <summary>Rotates the API key id + secret for a reseller; returns the new plaintext secret ONCE.</summary>
    public async Task<IssuedCredentials> RotateKeyAsync(Reseller reseller, CancellationToken ct = default)
    {
        var creds = NewCredentials();
        reseller.ApiKeyId = creds.ApiKeyId;
        reseller.ApiSecretProtected = protector.Protect(creds.ApiSecret);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Rotated API key for reseller {ResellerId} (new key {KeyId})", reseller.Id, reseller.ApiKeyId);
        return creds;
    }

    /// <summary>
    /// Applies a signed token delta with a ledger entry (admin adjustment / refund). Throws if it
    /// would drive the balance negative. Returns the resulting balance.
    /// </summary>
    public async Task<int> AdjustTokensAsync(
        Reseller reseller, int delta, CreditLedgerKind kind, string? notes, CancellationToken ct = default)
    {
        var newBalance = reseller.TokenBalance + delta;
        if (newBalance < 0)
        {
            throw new InvalidOperationException("Adjustment would drive the token balance negative.");
        }

        reseller.TokenBalance = newBalance;
        db.CreditLedgerEntries.Add(new CreditLedgerEntry
        {
            ResellerId = reseller.Id,
            Delta = delta,
            Kind = kind,
            BalanceAfter = newBalance,
            Notes = notes,
            CreatedUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        return newBalance;
    }

    /// <summary>
    /// Grants <paramref name="quantity"/> tokens for a paid credit-pack order, IDEMPOTENTLY: a
    /// second call for the same order is a no-op (guarded by an existing Purchase ledger entry for
    /// that order). Returns true if tokens were granted this call.
    /// </summary>
    public async Task<bool> GrantTokensForOrderAsync(
        int resellerId, int quantity, int orderId, string orderNumber, CancellationToken ct = default)
    {
        var already = await db.CreditLedgerEntries
            .AnyAsync(l => l.ResellerId == resellerId
                           && l.Kind == CreditLedgerKind.Purchase
                           && l.RelatedOrderId == orderId, ct);
        if (already)
        {
            return false;
        }

        var reseller = await db.Resellers.FirstOrDefaultAsync(r => r.Id == resellerId, ct);
        if (reseller is null)
        {
            return false;
        }

        reseller.TokenBalance += quantity;
        db.CreditLedgerEntries.Add(new CreditLedgerEntry
        {
            ResellerId = resellerId,
            Delta = quantity,
            Kind = CreditLedgerKind.Purchase,
            BalanceAfter = reseller.TokenBalance,
            RelatedOrderId = orderId,
            Notes = $"Credit-pack order {orderNumber}",
            CreatedUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Granted {Qty} tokens to reseller {ResellerId} for order {OrderNumber} (balance {Balance})",
            quantity, resellerId, orderNumber, reseller.TokenBalance);
        return true;
    }

    private static IssuedCredentials NewCredentials()
        => new(ResellerSecretProtector.NewKeyId(), ResellerSecretProtector.NewSecret());

    private async Task EnsureRoleExistsAsync()
    {
        if (!await roleManager.RoleExistsAsync(Role))
        {
            await roleManager.CreateAsync(new IdentityRole(Role));
        }
    }
}
