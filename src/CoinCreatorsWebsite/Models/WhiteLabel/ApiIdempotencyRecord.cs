namespace CoinCreatorsWebsite.Models.WhiteLabel;

/// <summary>
/// Records the outcome of a successful, idempotency-keyed API write (a <c>POST /api/v1/builds</c>)
/// so a client retrying with the same <c>Idempotency-Key</c> gets the same result back without
/// double-spending a token. Scoped per reseller: the unique key is (ResellerId, IdempotencyKey).
/// </summary>
public class ApiIdempotencyRecord
{
    public int Id { get; set; }

    public int ResellerId { get; set; }

    /// <summary>The client-supplied <c>Idempotency-Key</c> header value.</summary>
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>The <see cref="CoinRequest"/> the original request created.</summary>
    public int CoinRequestId { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
