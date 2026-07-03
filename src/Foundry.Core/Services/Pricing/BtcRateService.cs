using System.Globalization;
using System.Text.Json;
using Foundry.Core.Models;
using Foundry.Core.Services.Payments;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Pricing;

/// <summary>
/// Singleton cache of the current GBP/crypto rates (BTC and LTC). Values are refreshed by
/// <see cref="CryptoRateRefresher"/>; this class only stores the last good value per coin and does
/// the GBP-&gt;smallest-unit arithmetic in decimal (never float). If a coin's rate has never been
/// fetched it falls back: BTC to the static marketing rate (<see cref="Models.Pricing.GbpPerBtc"/>
/// = GBP40,000), LTC to <see cref="PricingOptions.LitecoinFallbackGbp"/>. Implements both the unified
/// <see cref="ICryptoRateService"/> and the legacy BTC-only <see cref="IBtcRateService"/> facade.
/// </summary>
public sealed class CryptoRateService : ICryptoRateService, IBtcRateService
{
    // A reference-type box updated atomically so readers never tear a decimal mid-write.
    private sealed record Snapshot(decimal GbpPerCoin, DateTime? UpdatedUtc, bool IsLive);

    private readonly ILogger<CryptoRateService> _logger;
    private readonly decimal _ltcFallback;

    // One volatile box per coin. Indexed by (int)PaymentCoin.
    private volatile Snapshot _btc;
    private volatile Snapshot _ltc;

    public CryptoRateService(IOptions<PricingOptions> options, ILogger<CryptoRateService> logger)
    {
        _logger = logger;
        _ltcFallback = options.Value.LitecoinFallbackGbp > 0m ? options.Value.LitecoinFallbackGbp : 60m;
        _btc = new Snapshot(Models.Pricing.GbpPerBtc, null, IsLive: false);
        _ltc = new Snapshot(_ltcFallback, null, IsLive: false);
    }

    private Snapshot Box(PaymentCoin coin) => coin == PaymentCoin.Litecoin ? _ltc : _btc;

    private decimal Fallback(PaymentCoin coin) => coin == PaymentCoin.Litecoin ? _ltcFallback : Models.Pricing.GbpPerBtc;

    // ---- ICryptoRateService ----

    public decimal GbpPer(PaymentCoin coin) => Box(coin).GbpPerCoin;

    public bool IsLive(PaymentCoin coin) => Box(coin).IsLive;

    public DateTime? UpdatedUtc(PaymentCoin coin) => Box(coin).UpdatedUtc;

    public long ToSmallestUnit(PaymentCoin coin, decimal gbp)
    {
        if (gbp <= 0m)
        {
            return 0L;
        }

        var rate = Box(coin).GbpPerCoin;
        if (rate <= 0m)
        {
            rate = Fallback(coin);
        }

        var units = decimal.Round(gbp / rate * CoinMeta.UnitsPerCoin, MidpointRounding.AwayFromZero);
        if (units < 0m)
        {
            return 0L;
        }
        if (units > long.MaxValue)
        {
            return long.MaxValue;
        }
        return (long)units;
    }

    public decimal GbpToCoin(PaymentCoin coin, decimal gbp)
    {
        if (gbp <= 0m)
        {
            return 0m;
        }
        var rate = Box(coin).GbpPerCoin;
        if (rate <= 0m)
        {
            rate = Fallback(coin);
        }
        return gbp / rate;
    }

    // ---- IBtcRateService (legacy BTC-only facade) ----

    public decimal GbpPerBtc => GbpPer(PaymentCoin.Bitcoin);
    public bool HasLiveRate => IsLive(PaymentCoin.Bitcoin);
    public DateTime? LastUpdatedUtc => UpdatedUtc(PaymentCoin.Bitcoin);
    public long GbpToSatoshis(decimal gbp) => ToSmallestUnit(PaymentCoin.Bitcoin, gbp);
    public decimal GbpToBtc(decimal gbp) => GbpToCoin(PaymentCoin.Bitcoin, gbp);

    // ---- Mutation ----

    /// <summary>
    /// Replaces a coin's cached rate with a freshly fetched value. Ignored (with a warning) if the
    /// candidate is not a plausible positive number; the last good value is retained.
    /// </summary>
    internal void Update(PaymentCoin coin, decimal newRate)
    {
        if (newRate <= 0m || newRate > 100_000_000m)
        {
            _logger.LogWarning("Ignoring implausible {Coin}/GBP rate {Rate}; keeping {Old}",
                coin, newRate, Box(coin).GbpPerCoin);
            return;
        }

        var old = Box(coin).GbpPerCoin;
        var snap = new Snapshot(newRate, DateTime.UtcNow, IsLive: true);
        if (coin == PaymentCoin.Litecoin)
        {
            _ltc = snap;
        }
        else
        {
            _btc = snap;
        }

        _logger.LogInformation("{Coin}/GBP rate updated: {Old} -> {New} (GBP/{Ticker})",
            coin,
            old.ToString("0.00", CultureInfo.InvariantCulture),
            newRate.ToString("0.00", CultureInfo.InvariantCulture),
            CoinMeta.Ticker(coin));
    }

    /// <summary>
    /// Parses a provider response body into one or more GBP rates keyed by coin. Returns an empty
    /// dictionary on any parse miss so the caller can try the next source. Never throws.
    /// </summary>
    internal static Dictionary<PaymentCoin, decimal> Parse(string kind, string body, ILogger logger)
    {
        var result = new Dictionary<PaymentCoin, decimal>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            switch (kind)
            {
                case "coingecko":
                    // { "bitcoin": { "gbp": 52134.0 }, "litecoin": { "gbp": 60.0 } }
                    if (root.TryGetProperty("bitcoin", out var btc)
                        && btc.TryGetProperty("gbp", out var bg)
                        && bg.TryGetDecimal(out var cgBtc))
                    {
                        result[PaymentCoin.Bitcoin] = cgBtc;
                    }
                    if (root.TryGetProperty("litecoin", out var ltc)
                        && ltc.TryGetProperty("gbp", out var lg)
                        && lg.TryGetDecimal(out var cgLtc))
                    {
                        result[PaymentCoin.Litecoin] = cgLtc;
                    }
                    break;

                case "coinbase":
                    // { "data": { "currency": "BTC", "rates": { "GBP": "52134.0", ... } } }
                    if (TryCoinbaseGbp(root, out var cb))
                    {
                        result[PaymentCoin.Bitcoin] = cb;
                    }
                    break;

                case "coinbase-ltc":
                    if (TryCoinbaseGbp(root, out var cbLtc))
                    {
                        result[PaymentCoin.Litecoin] = cbLtc;
                    }
                    break;

                case "blockchain":
                    // { "GBP": { "last": 52134.0, "buy": ..., "sell": ... }, ... }
                    if (root.TryGetProperty("GBP", out var biGbp)
                        && biGbp.TryGetProperty("last", out var last)
                        && last.TryGetDecimal(out var bi))
                    {
                        result[PaymentCoin.Bitcoin] = bi;
                    }
                    break;

                default:
                    logger.LogWarning("Unknown rate source kind '{Kind}'", kind);
                    break;
            }
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Failed to parse {Kind} rate response", kind);
        }

        return result;
    }

    private static bool TryCoinbaseGbp(JsonElement root, out decimal value)
    {
        value = 0m;
        if (root.TryGetProperty("data", out var data)
            && data.TryGetProperty("rates", out var rates)
            && rates.TryGetProperty("GBP", out var gbp)
            && decimal.TryParse(gbp.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }
        return false;
    }
}

/// <summary>
/// Background service that refreshes the cached GBP/crypto rates "fairly regularly" (default every
/// 5 minutes, configurable). It tries each configured keyless source in order, applying every coin
/// rate a source yields, and stops once BOTH coins have a fresh value this cycle. On total failure
/// for a coin it keeps the last good value (or static fallback) and logs a warning  -  the order flow
/// never crashes on a rate miss. Logs the refresh per coin.
/// </summary>
public sealed class CryptoRateRefresher(
    CryptoRateService rate,
    IHttpClientFactory httpFactory,
    IOptions<PricingOptions> options,
    Foundry.Core.Services.Diagnostics.IWorkerHeartbeatRegistry heartbeats,
    ILogger<CryptoRateRefresher> logger) : BackgroundService
{
    /// <summary>The named HttpClient used for rate fetches (configured in Program.cs).</summary>
    public const string HttpClientName = "CryptoRate";

    /// <summary>The worker name reported to the heartbeat registry (admin "Worker health" board).</summary>
    private const string HeartbeatName = "CryptoRateRefresher";

    private readonly PricingOptions _opts = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = Math.Max(1, _opts.RateRefreshMinutes);
        var interval = TimeSpan.FromMinutes(minutes);

        // Fetch once immediately so the cache is warm shortly after startup.
        await RefreshAsync(stoppingToken);

        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RefreshAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        var sources = _opts.Sources;
        if (sources is null || sources.Length == 0)
        {
            logger.LogWarning("No crypto rate sources configured; keeping last rates.");
            return;
        }

        var client = httpFactory.CreateClient(HttpClientName);
        var stillNeeded = new HashSet<PaymentCoin> { PaymentCoin.Bitcoin, PaymentCoin.Litecoin };

        foreach (var src in sources)
        {
            if (ct.IsCancellationRequested || stillNeeded.Count == 0)
            {
                break;
            }
            if (string.IsNullOrWhiteSpace(src.Url))
            {
                continue;
            }

            try
            {
                using var resp = await client.GetAsync(src.Url, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    logger.LogWarning("Rate source {Source} returned {Status}", src.Name, (int)resp.StatusCode);
                    continue;
                }

                var body = await resp.Content.ReadAsStringAsync(ct);
                var parsed = CryptoRateService.Parse(src.Kind, body, logger);
                foreach (var (coin, value) in parsed)
                {
                    if (stillNeeded.Remove(coin))
                    {
                        rate.Update(coin, value);
                    }
                }

                if (parsed.Count == 0)
                {
                    logger.LogWarning("Rate source {Source} response did not contain a usable GBP rate", src.Name);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Network error, timeout, 429, DNS, etc. Try the next source.
                logger.LogWarning(ex, "Rate source {Source} failed; trying next", src.Name);
            }
        }

        foreach (var coin in stillNeeded)
        {
            logger.LogWarning("No live {Coin} rate this cycle; keeping {Rate} GBP/{Ticker} (live={Live})",
                coin, rate.GbpPer(coin), CoinMeta.Ticker(coin), rate.IsLive(coin));
        }

        heartbeats.Beat(HeartbeatName, stillNeeded.Count == 0
            ? "refreshed BTC + LTC"
            : $"refreshed (stale: {string.Join(", ", stillNeeded.Select(CoinMeta.Ticker))})");
    }
}
