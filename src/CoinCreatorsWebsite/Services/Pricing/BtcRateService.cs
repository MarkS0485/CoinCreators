using System.Globalization;
using System.Text.Json;
using CoinCreatorsWebsite.Models;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Services.Pricing;

/// <summary>
/// Singleton cache of the current GBP/BTC rate. The value is refreshed by
/// <see cref="BtcRateRefresher"/>; this class only stores the last good value and does the
/// GBP-&gt;sats arithmetic in decimal (never float). If a rate has never been fetched, it
/// falls back to the static marketing rate (<see cref="Models.Pricing.GbpPerBtc"/> = £40,000).
/// </summary>
public sealed class BtcRateService(ILogger<BtcRateService> logger) : IBtcRateService
{
    // A reference-type box updated atomically so readers never tear a decimal mid-write.
    private sealed record Snapshot(decimal GbpPerBtc, DateTime? UpdatedUtc, bool IsLive);

    private volatile Snapshot _current = new(Models.Pricing.GbpPerBtc, null, IsLive: false);

    public decimal GbpPerBtc => _current.GbpPerBtc;
    public bool HasLiveRate => _current.IsLive;
    public DateTime? LastUpdatedUtc => _current.UpdatedUtc;

    public long GbpToSatoshis(decimal gbp)
    {
        if (gbp <= 0m)
        {
            return 0L;
        }

        var rate = _current.GbpPerBtc;
        // Defensive: a zero/negative rate would blow up or produce nonsense — fall back.
        if (rate <= 0m)
        {
            rate = Models.Pricing.GbpPerBtc;
        }

        var sats = decimal.Round(gbp / rate * Models.Pricing.SatoshisPerBtc, MidpointRounding.AwayFromZero);
        // Clamp into a sane long range; an order will never legitimately exceed this.
        if (sats < 0m)
        {
            return 0L;
        }
        if (sats > long.MaxValue)
        {
            return long.MaxValue;
        }
        return (long)sats;
    }

    public decimal GbpToBtc(decimal gbp)
    {
        if (gbp <= 0m)
        {
            return 0m;
        }
        var rate = _current.GbpPerBtc;
        if (rate <= 0m)
        {
            rate = Models.Pricing.GbpPerBtc;
        }
        return gbp / rate;
    }

    /// <summary>
    /// Replaces the cached rate with a freshly fetched value. Ignored (with a warning) if the
    /// candidate is not a plausible positive number; the last good value is retained.
    /// </summary>
    internal void Update(decimal newRate)
    {
        if (newRate <= 0m || newRate > 100_000_000m)
        {
            logger.LogWarning("Ignoring implausible BTC/GBP rate {Rate}; keeping {Old}", newRate, _current.GbpPerBtc);
            return;
        }

        var old = _current.GbpPerBtc;
        _current = new Snapshot(newRate, DateTime.UtcNow, IsLive: true);
        logger.LogInformation("BTC/GBP rate updated: {Old} -> {New} (£/BTC)", old.ToString("0.00", CultureInfo.InvariantCulture),
            newRate.ToString("0.00", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Parses a provider response body into a GBP/BTC rate. Returns null on any parse miss so
    /// the caller can try the next source. Never throws.
    /// </summary>
    internal static decimal? Parse(string kind, string body, ILogger logger)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            switch (kind)
            {
                case "coingecko":
                    // { "bitcoin": { "gbp": 52134.0 } }
                    if (root.TryGetProperty("bitcoin", out var btc)
                        && btc.TryGetProperty("gbp", out var gbp)
                        && gbp.TryGetDecimal(out var cg))
                    {
                        return cg;
                    }
                    break;

                case "coinbase":
                    // { "data": { "currency": "BTC", "rates": { "GBP": "52134.0", ... } } }
                    if (root.TryGetProperty("data", out var data)
                        && data.TryGetProperty("rates", out var rates)
                        && rates.TryGetProperty("GBP", out var cbGbp)
                        && decimal.TryParse(cbGbp.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var cb))
                    {
                        return cb;
                    }
                    break;

                case "blockchain":
                    // { "GBP": { "last": 52134.0, "buy": ..., "sell": ... }, ... }
                    if (root.TryGetProperty("GBP", out var biGbp)
                        && biGbp.TryGetProperty("last", out var last)
                        && last.TryGetDecimal(out var bi))
                    {
                        return bi;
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

        return null;
    }
}

/// <summary>
/// Background service that refreshes the cached GBP/BTC rate "fairly regularly" (default every
/// 5 minutes, configurable). It tries each configured keyless source in order and uses the
/// first that returns a plausible rate. On total failure it keeps the last good value and logs
/// a warning — the order flow never crashes on a rate miss.
/// </summary>
public sealed class BtcRateRefresher(
    BtcRateService rate,
    IHttpClientFactory httpFactory,
    IOptions<PricingOptions> options,
    ILogger<BtcRateRefresher> logger) : BackgroundService
{
    /// <summary>The named HttpClient used for rate fetches (configured in Program.cs).</summary>
    public const string HttpClientName = "BtcRate";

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
            logger.LogWarning("No BTC rate sources configured; keeping {Rate} £/BTC", rate.GbpPerBtc);
            return;
        }

        var client = httpFactory.CreateClient(HttpClientName);

        foreach (var src in sources)
        {
            if (ct.IsCancellationRequested)
            {
                return;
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
                var parsed = BtcRateService.Parse(src.Kind, body, logger);
                if (parsed is { } value)
                {
                    rate.Update(value);
                    return; // First success wins.
                }

                logger.LogWarning("Rate source {Source} response did not contain a usable GBP rate", src.Name);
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

        logger.LogWarning("All BTC rate sources failed this cycle; keeping last rate {Rate} £/BTC (live={Live})",
            rate.GbpPerBtc, rate.HasLiveRate);
    }
}
