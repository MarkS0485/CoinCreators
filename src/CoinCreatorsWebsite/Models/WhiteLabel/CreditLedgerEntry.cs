namespace CoinCreatorsWebsite.Models.WhiteLabel;

/// <summary>Why a credit-ledger entry moved the balance.</summary>
public enum CreditLedgerKind
{
    /// <summary>Tokens granted when a credit-pack order was paid.</summary>
    Purchase,

    /// <summary>One token consumed by an API build.</summary>
    Spend,

    /// <summary>A manual admin adjustment (+/-).</summary>
    AdminAdjust,

    /// <summary>Tokens returned (e.g. a failed build refund).</summary>
    Refund,
}

/// <summary>
/// One append-only entry in a reseller's build-token ledger. Every change to
/// <see cref="Reseller.TokenBalance"/> writes a row here so the balance is fully auditable.
/// <see cref="BalanceAfter"/> snapshots the resulting balance for at-a-glance reconciliation.
/// </summary>
public class CreditLedgerEntry
{
    public int Id { get; set; }

    public int ResellerId { get; set; }
    public Reseller? Reseller { get; set; }

    /// <summary>Signed token delta: positive for Purchase/Refund/credit AdminAdjust, negative for Spend.</summary>
    public int Delta { get; set; }

    public CreditLedgerKind Kind { get; set; }

    /// <summary>The token balance immediately after this entry was applied.</summary>
    public int BalanceAfter { get; set; }

    /// <summary>The credit-pack <see cref="Order"/> that granted the tokens, if this is a Purchase.</summary>
    public int? RelatedOrderId { get; set; }

    /// <summary>The <see cref="CoinRequest"/> a Spend produced, if this is an API build.</summary>
    public int? RelatedCoinRequestId { get; set; }

    /// <summary>Free-text note (e.g. the admin reason, the idempotency key, or the order number).</summary>
    public string? Notes { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
