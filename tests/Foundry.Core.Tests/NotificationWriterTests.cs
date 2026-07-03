using System.Diagnostics;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Discord;
using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The <see cref="NotificationWriter"/> drain: it creates a coin's Discord channel on first delivery when
/// the owner is linked (persisting the id), reuses it idempotently on later deliveries, and skips delivery
/// (no channel) when the owner has not linked Discord.
/// </summary>
public class NotificationWriterTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;

    public NotificationWriterTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private sealed class FakeDiscordClient : IDiscordClient
    {
        public bool Enabled { get; set; } = true;
        public int CreateCalls { get; private set; }
        public int RoleCreateCalls { get; private set; }
        public List<(string User, string Role)> RoleAssignments { get; } = [];
        public List<(string Channel, string Text)> Posts { get; } = [];

        public Task<string?> CreateRoleAsync(string roleName, CancellationToken ct)
        {
            RoleCreateCalls++;
            return Task.FromResult<string?>("role-1");
        }
        public Task<string?> EnsureRoleAsync(string roleName, CancellationToken ct) => Task.FromResult<string?>("dev-role");
        public Task<string?> CreateCoinChannelAsync(string channelName, string? orderRoleId, CancellationToken ct)
        {
            CreateCalls++;
            return Task.FromResult<string?>("chan-1");
        }
        public List<string> StandingEnsured { get; } = [];
        public Task<string?> EnsureStandingChannelAsync(string channelName, CancellationToken ct)
        {
            StandingEnsured.Add(channelName);
            return Task.FromResult<string?>($"ops-{channelName}");
        }
        public Task<bool> AddMemberRoleAsync(string u, string r, CancellationToken ct)
        {
            RoleAssignments.Add((u, r));
            return Task.FromResult(true);
        }
        public Task<bool> RemoveMemberRoleAsync(string u, string r, CancellationToken ct) => Task.FromResult(true);
        public Task<string?> CreatePermanentInviteAsync(string channelId, CancellationToken ct) => Task.FromResult<string?>("https://discord.gg/abc");
        public Task<bool> PostMessageAsync(string channelId, string text, CancellationToken ct)
        {
            Posts.Add((channelId, text));
            return Task.FromResult(true);
        }
        public Task<bool> AddGuildMemberAsync(string u, string t, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class NoopSlackNotifier : ISlackNotifier
    {
        public bool Enabled => false;
        public Task EnsureInitializedAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<bool> PostAsync(SlackChannelKind kind, string text, CancellationToken ct) => Task.FromResult(false);
    }

    private int SeedCoin(string owner, bool linked)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var coin = new CoinRequest { OwnerUserId = owner, Name = "Bit", Ticker = "BTC", Status = CoinRequestStatus.Submitted };
        db.CoinRequests.Add(coin);
        if (linked)
            db.DiscordUserLinks.Add(new DiscordUserLink { UserId = owner, DiscordUserId = "777", GuildMember = true });
        db.SaveChanges();
        return coin.Id;
    }

    private (NotificationWriter writer, NotificationDispatcher dispatcher, FakeDiscordClient discord) BuildWriter()
    {
        var dispatcher = TestNotifications.Dispatcher();
        var discord = new FakeDiscordClient();
        var provisioner = new DiscordOrderProvisioner(discord, NullLogger<DiscordOrderProvisioner>.Instance);
        var writer = new NotificationWriter(
            dispatcher,
            _provider.GetRequiredService<IServiceScopeFactory>(),
            discord,
            new DiscordOpsChannels(),
            provisioner,
            new NoopSlackNotifier(),
            NullLogger<NotificationWriter>.Instance);
        return (writer, dispatcher, discord);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(20);
    }

    [Fact]
    public async Task LinkedOwner_CreatesChannelOnce_ThenReusesIt()
    {
        var coinId = SeedCoin("u1", linked: true);
        var (writer, dispatcher, discord) = BuildWriter();

        dispatcher.EnqueueDiscord(coinId, DiscordEvent.CoinCreated, "first");
        await writer.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => discord.Posts.Count >= 1);

        // Channel created once and the id persisted.
        Assert.Equal(1, discord.CreateCalls);
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var coin = await db.CoinRequests.FindAsync(coinId);
            Assert.Equal("chan-1", coin!.DiscordChannelId);
        }

        // A second event reuses the channel  -  no second create.
        dispatcher.EnqueueDiscord(coinId, DiscordEvent.BuildSucceeded, "second");
        await WaitUntilAsync(() => discord.Posts.Count >= 2);
        Assert.Equal(1, discord.CreateCalls);
        Assert.Equal(2, discord.Posts.Count);

        await writer.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task UnlinkedOwner_CreatesNoChannel_AndPostsNothing()
    {
        var coinId = SeedCoin("u2", linked: false);
        var (writer, dispatcher, discord) = BuildWriter();

        dispatcher.EnqueueDiscord(coinId, DiscordEvent.CoinCreated, "hi");
        await writer.StartAsync(CancellationToken.None);
        // Give the drain time to process and decide to skip.
        await WaitUntilAsync(() => false, timeoutMs: 400);

        Assert.Equal(0, discord.CreateCalls);
        Assert.Empty(discord.Posts);

        await writer.StopAsync(CancellationToken.None);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
