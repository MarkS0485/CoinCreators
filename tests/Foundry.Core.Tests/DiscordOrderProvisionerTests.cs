using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Discord;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The <see cref="DiscordOrderProvisioner"/> role model (Task 12): it creates the order ROLE once (persisting
/// <see cref="CoinRequest.DiscordRoleId"/>), creates the channel granting that role, assigns the linked owner
/// the role (membership IS the access), and is idempotent on a second call (no duplicate role/channel).
/// </summary>
public class DiscordOrderProvisionerTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly DbContextOptions<AppDbContext> _options;

    public DiscordOrderProvisionerTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
    }

    private sealed class FakeDiscord : IDiscordClient
    {
        public bool Enabled { get; set; } = true;
        public int RoleCreates { get; private set; }
        public int ChannelCreates { get; private set; }
        public List<(string User, string Role)> Assignments { get; } = [];
        public string? LastChannelRoleArg { get; private set; }

        public Task<string?> CreateRoleAsync(string roleName, CancellationToken ct)
        {
            RoleCreates++;
            return Task.FromResult<string?>("role-" + roleName);
        }
        public Task<string?> EnsureRoleAsync(string roleName, CancellationToken ct) => Task.FromResult<string?>("dev-role");
        public Task<string?> CreateCoinChannelAsync(string channelName, string? orderRoleId, CancellationToken ct)
        {
            ChannelCreates++;
            LastChannelRoleArg = orderRoleId;
            return Task.FromResult<string?>("chan-" + channelName);
        }
        public Task<string?> EnsureStandingChannelAsync(string channelName, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<bool> AddMemberRoleAsync(string discordUserId, string roleId, CancellationToken ct)
        {
            Assignments.Add((discordUserId, roleId));
            return Task.FromResult(true);
        }
        public Task<bool> RemoveMemberRoleAsync(string u, string r, CancellationToken ct) => Task.FromResult(true);
        public Task<string?> CreatePermanentInviteAsync(string channelId, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<bool> PostMessageAsync(string channelId, string content, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> AddGuildMemberAsync(string u, string t, CancellationToken ct) => Task.FromResult(true);
    }

    private int SeedCoin()
    {
        using var db = new AppDbContext(_options);
        var coin = new CoinRequest { OwnerUserId = "u1", Name = "Bit", Ticker = "BTC", Status = CoinRequestStatus.Submitted };
        db.CoinRequests.Add(coin);
        db.SaveChanges();
        return coin.Id;
    }

    [Fact]
    public async Task EnsureOrderAccess_CreatesRoleAndChannel_AssignsOwner_AndPersistsIds()
    {
        var coinId = SeedCoin();
        var discord = new FakeDiscord();
        var provisioner = new DiscordOrderProvisioner(discord, NullLogger<DiscordOrderProvisioner>.Instance);

        string? channelId;
        using (var db = new AppDbContext(_options))
        {
            var coin = await db.CoinRequests.FindAsync(coinId);
            channelId = await provisioner.EnsureOrderAccessAsync(db, coin!, "777", CancellationToken.None);
        }

        Assert.Equal($"chan-order-{coinId}", channelId);
        Assert.Equal(1, discord.RoleCreates);
        Assert.Equal(1, discord.ChannelCreates);
        // The channel was created granting the order role (not a per-user overwrite).
        Assert.Equal($"role-order-{coinId}", discord.LastChannelRoleArg);
        // The owner was assigned the order role (membership IS the access).
        Assert.Contains(("777", $"role-order-{coinId}"), discord.Assignments);

        // Ids persisted.
        using (var db = new AppDbContext(_options))
        {
            var coin = await db.CoinRequests.FindAsync(coinId);
            Assert.Equal($"role-order-{coinId}", coin!.DiscordRoleId);
            Assert.Equal($"chan-order-{coinId}", coin.DiscordChannelId);
        }
    }

    [Fact]
    public async Task EnsureOrderAccess_Idempotent_NoDuplicateRoleOrChannel_OnSecondCall()
    {
        var coinId = SeedCoin();
        var discord = new FakeDiscord();
        var provisioner = new DiscordOrderProvisioner(discord, NullLogger<DiscordOrderProvisioner>.Instance);

        using (var db = new AppDbContext(_options))
        {
            var coin = await db.CoinRequests.FindAsync(coinId);
            await provisioner.EnsureOrderAccessAsync(db, coin!, "777", CancellationToken.None);
        }
        using (var db = new AppDbContext(_options))
        {
            var coin = await db.CoinRequests.FindAsync(coinId);
            await provisioner.EnsureOrderAccessAsync(db, coin!, "777", CancellationToken.None);
        }

        // Role + channel created exactly once across two calls; role re-assigned each time (idempotent on Discord).
        Assert.Equal(1, discord.RoleCreates);
        Assert.Equal(1, discord.ChannelCreates);
        Assert.Equal(2, discord.Assignments.Count);
    }

    [Fact]
    public async Task EnsureOrderAccess_Disabled_NoCallsNoChange()
    {
        var coinId = SeedCoin();
        var discord = new FakeDiscord { Enabled = false };
        var provisioner = new DiscordOrderProvisioner(discord, NullLogger<DiscordOrderProvisioner>.Instance);

        using var db = new AppDbContext(_options);
        var coin = await db.CoinRequests.FindAsync(coinId);
        var channelId = await provisioner.EnsureOrderAccessAsync(db, coin!, "777", CancellationToken.None);

        Assert.Null(channelId);
        Assert.Equal(0, discord.RoleCreates);
        Assert.Equal(0, discord.ChannelCreates);
        Assert.Empty(discord.Assignments);
    }

    public void Dispose() => _conn.Dispose();
}
