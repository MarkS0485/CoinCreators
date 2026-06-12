using System.Text;
using Foundry.Core.Data;
using Foundry.Core.Services.Api.Hmac;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Services.Api;

/// <summary>
/// Resolves an HMAC signing key by <c>ApiKeyId</c> for an ACTIVE reseller, unprotecting the stored
/// secret via <see cref="ResellerSecretProtector"/>. Returns null for unknown/inactive keys, or
/// when the protected secret can no longer be decrypted (key-ring rotation/corruption).
/// </summary>
public sealed class ResellerHmacKeyResolver(
    AppDbContext db,
    ResellerSecretProtector protector,
    NotificationDispatcher notifications,
    ILogger<ResellerHmacKeyResolver> logger) : IHmacKeyResolver
{
    public async Task<HmacKeyMaterial?> ResolveAsync(string keyId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(keyId))
        {
            return null;
        }

        var reseller = await db.Resellers
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ApiKeyId == keyId && r.Active, cancellationToken)
            .ConfigureAwait(false);

        if (reseller is null)
        {
            return null;
        }

        string secret;
        try
        {
            secret = protector.Unprotect(reseller.ApiSecretProtected);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not unprotect API secret for reseller {ResellerId} (key {KeyId}); the key must be rotated.",
                reseller.Id, keyId);
            notifications.OpsError(SlackChannelKind.Stack, $"Could not unprotect API secret for reseller {reseller.Id} (key {keyId})", ex);
            return null;
        }

        return new HmacKeyMaterial(Encoding.UTF8.GetBytes(secret), reseller.Id, reseller.OwnerUserId);
    }
}
