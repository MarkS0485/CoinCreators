using CoinCreatorsWebsite.Models;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>Resolves the right <see cref="IBlockExplorerClient"/> for a coin.</summary>
public interface IExplorerClientFactory
{
    /// <summary>The rotating explorer client watching <paramref name="coin"/>'s addresses.</summary>
    IBlockExplorerClient For(PaymentCoin coin);
}

/// <summary>
/// Builds and caches one <see cref="RotatingExplorerClient"/> per coin from that coin's
/// configured <see cref="CoinPaymentOptions.Explorers"/>. The Esplora REST shape is identical
/// across mempool.space-style instances (incl. litecoinspace), so the same parser/HTTP client is
/// reused; only the base URLs differ. Singleton so per-provider backoff/rotation state persists.
/// </summary>
public sealed class ExplorerClientFactory : IExplorerClientFactory
{
    private readonly Dictionary<PaymentCoin, RotatingExplorerClient> _clients = new();

    public ExplorerClientFactory(
        EsploraClient esplora,
        IOptions<PaymentsOptions> options,
        ILoggerFactory loggerFactory)
    {
        var opts = options.Value;
        foreach (var coin in Enum.GetValues<PaymentCoin>())
        {
            var endpoints = opts.For(coin)?.Explorers ?? [];
            var logger = loggerFactory.CreateLogger($"{nameof(RotatingExplorerClient)}.{coin}");
            _clients[coin] = new RotatingExplorerClient(esplora, endpoints, logger);
        }
    }

    public IBlockExplorerClient For(PaymentCoin coin)
        => _clients.TryGetValue(coin, out var c)
            ? c
            : throw new InvalidOperationException($"No explorer client configured for {coin}.");
}
