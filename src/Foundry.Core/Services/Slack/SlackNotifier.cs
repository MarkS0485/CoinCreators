using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Slack;

/// <summary>
/// Singleton <see cref="ISlackNotifier"/>: maps a <see cref="SlackChannelKind"/> to a configured channel
/// name, resolves that name to a channel id via <see cref="ISlackClient"/> (created/looked-up once and
/// cached), and posts. Initialization is guarded by a <see cref="SemaphoreSlim"/> so concurrent first-posts
/// resolve the channels exactly once.
/// </summary>
public sealed class SlackNotifier : ISlackNotifier, IDisposable
{
    private readonly ISlackClient _client;
    private readonly IOptionsMonitor<SlackOptions> _options;
    private readonly ILogger<SlackNotifier> _log;

    private readonly ConcurrentDictionary<SlackChannelKind, string> _channelIds = new();
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SlackNotifier(ISlackClient client, IOptionsMonitor<SlackOptions> options, ILogger<SlackNotifier> log)
    {
        _client = client;
        _options = options;
        _log = log;
    }

    /// <summary>Disposes the init gate (the DI container disposes this singleton at shutdown).</summary>
    public void Dispose() => _initLock.Dispose();

    public bool Enabled => _client.Enabled;

    public async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized) return;
        if (!_client.Enabled) return;

        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;
            var opts = _options.CurrentValue;
            var routes = opts.Routes().ToList();
            var resolved = 0;
            foreach (var (kind, name) in routes)
            {
                var id = await _client.EnsureChannelAsync(name, opts.AutoCreateChannels, ct);
                if (id is not null)
                {
                    _channelIds[kind] = id;
                    resolved++;
                }
            }
            _log.LogInformation("Slack: initialized {Resolved}/{Total} channels.", resolved, routes.Count);
            // Mark initialized even on partial success so we don't re-scan every post; a missing channel is
            // retried only on the next process start (or an admin "send test" which re-resolves lazily below).
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<bool> PostAsync(SlackChannelKind kind, string text, CancellationToken ct)
    {
        if (!_client.Enabled) return false;
        try
        {
            await EnsureInitializedAsync(ct);

            if (!_channelIds.TryGetValue(kind, out var channelId))
            {
                // Lazy resolve a single channel that failed/was-added since startup.
                var opts = _options.CurrentValue;
                channelId = await _client.EnsureChannelAsync(opts.ChannelFor(kind), opts.AutoCreateChannels, ct);
                if (channelId is null) return false;
                _channelIds[kind] = channelId;
            }

            return await _client.PostMessageAsync(channelId, text, ct);
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Slack: failed to post to {Kind}.", kind);
            return false;
        }
    }
}
