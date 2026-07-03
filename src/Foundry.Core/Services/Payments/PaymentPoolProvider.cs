using System.Text.Json;
using Foundry.Core.Models;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Payments;

/// <summary>
/// Loads and caches each enabled coin's PUBLIC receive-address pool from its configured
/// <see cref="CoinPaymentOptions.AddressesFile"/> at startup. Addresses are validated against the
/// coin's bech32 HRP (<c>bc1...</c>/<c>ltc1...</c>); junk/placeholder lines are skipped with a count.
/// The file is a flat JSON array of strings. Singleton: read once, served read-only thereafter.
/// The server holds NO private keys  -  only these public addresses.
/// </summary>
public sealed class PaymentPoolProvider
{
    private readonly Dictionary<PaymentCoin, IReadOnlyList<string>> _pools = new();
    private readonly PaymentsOptions _opts;

    public PaymentPoolProvider(
        IOptions<PaymentsOptions> options,
        IHostEnvironment env,
        NotificationDispatcher notifications,
        ILogger<PaymentPoolProvider> logger)
    {
        _opts = options.Value;

        foreach (var coin in Enum.GetValues<PaymentCoin>())
        {
            var coinOpts = _opts.For(coin);
            if (coinOpts is null || !coinOpts.Enabled)
            {
                _pools[coin] = [];
                logger.LogInformation("Payment pool for {Coin} disabled or not configured; 0 addresses loaded.", coin);
                continue;
            }

            var pool = LoadPool(coin, coinOpts, env.ContentRootPath, notifications, logger);
            _pools[coin] = pool;
        }
    }

    /// <summary>The validated, de-duplicated public address pool for a coin (empty if none/disabled).</summary>
    public IReadOnlyList<string> Pool(PaymentCoin coin)
        => _pools.TryGetValue(coin, out var p) ? p : [];

    /// <summary>True if the coin is enabled AND has at least one valid address loaded.</summary>
    public bool IsConfigured(PaymentCoin coin)
    {
        var coinOpts = _opts.For(coin);
        return coinOpts is { Enabled: true } && Pool(coin).Count > 0;
    }

    /// <summary>The coins that are enabled and have a usable pool (offered at checkout).</summary>
    public IReadOnlyList<PaymentCoin> EnabledCoins()
        => Enum.GetValues<PaymentCoin>().Where(IsConfigured).ToList();

    private static IReadOnlyList<string> LoadPool(
        PaymentCoin coin, CoinPaymentOptions coinOpts, string contentRoot, NotificationDispatcher notifications, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(coinOpts.AddressesFile))
        {
            logger.LogWarning("No AddressesFile configured for {Coin}; 0 addresses loaded.", coin);
            return [];
        }

        var path = Path.IsPathRooted(coinOpts.AddressesFile)
            ? coinOpts.AddressesFile
            : Path.Combine(contentRoot, coinOpts.AddressesFile);

        if (!File.Exists(path))
        {
            logger.LogWarning("Address pool file for {Coin} not found at {Path}; 0 addresses loaded.", coin, path);
            return [];
        }

        string[] raw;
        try
        {
            var json = File.ReadAllText(path);
            raw = JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            logger.LogError(ex, "Failed to read/parse address pool for {Coin} from {Path}; 0 addresses loaded.", coin, path);
            notifications.OpsError(SlackChannelKind.Systems, $"Failed to read/parse address pool for {coin} from {path}", ex);
            return [];
        }

        var total = raw.Length;
        var valid = BtcAddress.ValidPool(raw, coin);
        var skipped = total - valid.Count;

        logger.LogInformation(
            "Loaded and validated {Valid} {Coin} address(es) from {Path} ({Skipped} skipped of {Total} as junk/placeholder/duplicate).",
            valid.Count, coin, path, skipped, total);

        return valid;
    }
}
