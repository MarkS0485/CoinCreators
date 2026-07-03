using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Slack;

/// <summary>
/// One-shot hosted service that creates/verifies the Slack channels on startup, so the workspace is ready
/// before any error needs routing. When Slack is disabled it is a no-op. Failures are logged, never fatal  -
/// a missing scope or an unreachable Slack must not stop the app booting (the notifier degrades to dropping
/// posts for any channel that didn't resolve).
/// </summary>
public sealed class SlackChannelInitializer : BackgroundService
{
    private readonly ISlackNotifier _notifier;
    private readonly IOptionsMonitor<SlackOptions> _options;
    private readonly ILogger<SlackChannelInitializer> _log;

    public SlackChannelInitializer(
        ISlackNotifier notifier, IOptionsMonitor<SlackOptions> options, ILogger<SlackChannelInitializer> log)
    {
        _notifier = notifier;
        _options = options;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.CurrentValue.Enabled)
            return;

        try
        {
            await _notifier.EnsureInitializedAsync(stoppingToken);
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Slack: channel initialization failed at startup; posts will be best-effort.");
        }
    }
}
