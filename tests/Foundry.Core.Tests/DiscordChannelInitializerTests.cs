using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// <see cref="DiscordChannelInitializer"/>: at startup it ensures one standing channel per Slack ops kind,
/// records the ids in <see cref="DiscordOpsChannels"/>, and posts a boot banner to the server channel.
/// No-op when Discord or ops channels are disabled.
/// </summary>
public class DiscordChannelInitializerTests
{
    private sealed class FakeHostEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Foundry.Core";
        public string ContentRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private sealed class FakeDiscord : IDiscordClient
    {
        public bool Enabled { get; set; } = true;
        public List<string> Ensured { get; } = [];
        public List<(string Channel, string Text)> Posts { get; } = [];

        public Task<string?> EnsureStandingChannelAsync(string channelName, CancellationToken ct)
        {
            Ensured.Add(channelName);
            return Task.FromResult<string?>($"id-{channelName}");
        }
        public Task<string?> CreateCoinChannelAsync(string n, string? o, CancellationToken ct) => Task.FromResult<string?>("coin");
        public Task<bool> GrantUserChannelAccessAsync(string c, string u, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> RevokeUserChannelAccessAsync(string c, string u, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> PostMessageAsync(string channelId, string text, CancellationToken ct)
        {
            Posts.Add((channelId, text));
            return Task.FromResult(true);
        }
        public Task<bool> AddGuildMemberAsync(string u, string t, CancellationToken ct) => Task.FromResult(true);
    }

    private static DiscordChannelInitializer Make(FakeDiscord discord, DiscordOpsChannels ops, DiscordOptions discordOpts) =>
        new(discord, ops,
            new StaticOptionsMonitor<DiscordOptions>(discordOpts),
            new StaticOptionsMonitor<SlackOptions>(new SlackOptions()),
            TestNotifications.Dispatcher(),
            new FakeHostEnv(),
            NullLogger<DiscordChannelInitializer>.Instance);

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(20);
    }

    [Fact]
    public async Task Ensures_four_standing_channels_and_posts_banner()
    {
        var discord = new FakeDiscord();
        var ops = new DiscordOpsChannels();
        var init = Make(discord, ops, new DiscordOptions { Enabled = true, OpsChannelsEnabled = true });

        await init.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => discord.Posts.Count >= 1);

        // One per Slack route (forge-errors / stack-errors / systems-monitor / server-messages).
        Assert.Equal(4, discord.Ensured.Count);
        Assert.Contains("forge-errors", discord.Ensured);
        Assert.Contains("server-messages", discord.Ensured);
        // Ids cached for routing.
        Assert.Equal("id-forge-errors", ops.Get(SlackChannelKind.Forge));
        Assert.True(ops.Ready);
        // Boot banner posted to the server channel.
        Assert.Single(discord.Posts);
        Assert.Equal("id-server-messages", discord.Posts[0].Channel);
        Assert.Contains("Foundry.Core is up", discord.Posts[0].Text);

        await init.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task NoOp_when_ops_channels_disabled()
    {
        var discord = new FakeDiscord();
        var ops = new DiscordOpsChannels();
        var init = Make(discord, ops, new DiscordOptions { Enabled = true, OpsChannelsEnabled = false });

        await init.StartAsync(CancellationToken.None);
        await init.StopAsync(CancellationToken.None);

        Assert.Empty(discord.Ensured);
        Assert.Empty(discord.Posts);
        Assert.False(ops.Ready);
    }
}
