using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Foundry.Core.Tests;

/// <summary>
/// Regression for the "link to the server" Slack signal: a Forge build server connecting/disconnecting
/// must surface to <see cref="SlackChannelKind.Systems"/> (#systems-monitor), mirroring the cloud-box
/// provisioned/torn-down signals. The emission fires only on a genuine status transition  -  once on
/// Offline->Online (re)connect (not on steady-state heartbeat re-upserts) and once on Online->Offline.
/// </summary>
public class RemoteServerLinkSlackTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;

    public RemoteServerLinkSlackTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        services.AddScoped<ICostLedger, CostLedger>();
        services.Configure<SlackOptions>(_ => { });
        // Link/unlink are Info-severity lifecycle signals  -  assert them under Firehose (this test covers
        // the transition logic, not the errors-only policy).
        services.Configure<NotificationOptions>(o => o.Mode = NotificationMode.Firehose);
        services.AddSingleton<NotificationDispatcher>();
        services.AddScoped<RemoteServerService>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private async Task UpsertAsync(string agentId, int? cores = 8, int? ramGb = 32)
    {
        using var scope = _provider.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
        await svc.UpsertFromAgentAsync(agentId, ["build"], ["Bitcoin"], cores, ramGb);
    }

    private async Task MarkOfflineAsync(string agentId)
    {
        using var scope = _provider.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
        await svc.MarkOfflineAsync(agentId);
    }

    /// <summary>Drains every queued Slack notification so far.</summary>
    private List<SlackNotification> DrainSlack()
    {
        var dispatcher = _provider.GetRequiredService<NotificationDispatcher>();
        var items = new List<SlackNotification>();
        while (dispatcher.Slack.Reader.TryRead(out var item))
            items.Add(item);
        return items;
    }

    [Fact]
    public async Task First_link_emits_one_systems_message()
    {
        await UpsertAsync("forge-norway-1");

        var msgs = DrainSlack();
        Assert.Single(msgs);
        Assert.Equal(SlackChannelKind.Systems, msgs[0].Kind);
        Assert.Contains("Build server linked", msgs[0].Text, StringComparison.Ordinal);
        Assert.Contains("forge-norway-1", msgs[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reupsert_while_already_online_emits_nothing()
    {
        await UpsertAsync("forge-norway-1");
        DrainSlack(); // discard the initial link message

        // Steady-state heartbeat re-upsert: row is already Online -> no new Slack noise.
        await UpsertAsync("forge-norway-1");

        Assert.Empty(DrainSlack());
    }

    [Fact]
    public async Task Disconnect_after_link_emits_one_unlink_message()
    {
        await UpsertAsync("forge-norway-1");
        DrainSlack();

        await MarkOfflineAsync("forge-norway-1");

        var msgs = DrainSlack();
        Assert.Single(msgs);
        Assert.Equal(SlackChannelKind.Systems, msgs[0].Kind);
        Assert.Contains("Build server unlinked", msgs[0].Text, StringComparison.Ordinal);
        Assert.Contains("forge-norway-1", msgs[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Offline_when_already_offline_emits_nothing()
    {
        await UpsertAsync("forge-norway-1");
        await MarkOfflineAsync("forge-norway-1");
        DrainSlack();

        // Already Offline -> a second disconnect is a no-op signal.
        await MarkOfflineAsync("forge-norway-1");

        Assert.Empty(DrainSlack());
    }

    [Fact]
    public async Task Relink_after_disconnect_emits_again()
    {
        await UpsertAsync("forge-norway-1");
        await MarkOfflineAsync("forge-norway-1");
        DrainSlack();

        // Offline -> Online again is a genuine reconnect -> one more link message.
        await UpsertAsync("forge-norway-1");

        var msgs = DrainSlack();
        Assert.Single(msgs);
        Assert.Contains("Build server linked", msgs[0].Text, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
