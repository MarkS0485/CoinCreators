namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>A single transaction paying the watched address.</summary>
/// <param name="TxId">Transaction id.</param>
/// <param name="ValueSatoshis">Total value paid TO the watched address by this tx, in sats.</param>
/// <param name="Confirmed">True if mined; false if still in the mempool.</param>
/// <param name="Confirmations">Best-effort confirmation count (0 when unconfirmed/unknown).</param>
/// <param name="BlockTimeUtc">Block time when confirmed; null for mempool txs.</param>
/// <param name="SeenUtc">When we observed this tx (used as the freshness time for mempool txs).</param>
public record AddressTx(
    string TxId,
    long ValueSatoshis,
    bool Confirmed,
    int Confirmations,
    DateTime? BlockTimeUtc,
    DateTime SeenUtc);

/// <summary>All deposits paying a watched address, as reported by an explorer.</summary>
public record AddressDeposits(string Address, IReadOnlyList<AddressTx> Transactions);

/// <summary>
/// Read-only view over a Bitcoin address via a public block explorer. Receive-only:
/// there is no spend/sign surface here by design.
/// </summary>
public interface IBlockExplorerClient
{
    /// <summary>Fetch the transactions paying <paramref name="address"/>.</summary>
    Task<AddressDeposits> GetDepositsAsync(string address, CancellationToken ct);
}
