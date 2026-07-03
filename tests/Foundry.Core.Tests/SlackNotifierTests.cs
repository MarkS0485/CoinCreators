using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The <see cref="SlackNotifier"/> routing + channel-id caching: a post resolves the configured channel for
/// its kind once and reuses the cached id; a disabled integration posts nothing.
/// </summary>
public class SlackNotifierTests
{
    private sealed class FakeSlackClient(bool enabled = true) : ISlackClient
    {
        public bool Enabled { get; } = enabled;
        public List<string> Ensured { get; } = [];
        public List<(string Channel, string Text)> Posts { get; } = [];

        public Task<string?> EnsureChannelAsync(string name, bool autoCreate, CancellationToken ct)
        {
            Ensured.Add(name);
            return Task.FromResult<string?>($"id-{name}");
        }

        public Task<bool> PostMessageAsync(string channelId, string text, CancellationToken ct)
        {
            Posts.Add((channelId, text));
            return Task.FromResult(true);
        }
    }

    private static SlackNotifier Build(ISlackClient client) =>
        new(client, new StaticOptionsMonitor<SlackOptions>(new SlackOptions { Enabled = true }),
            NullLogger<SlackNotifier>.Instance);

    [Fact]
    public async Task PostAsync_RoutesToConfiguredChannel_AndCachesResolution()
    {
        var fake = new FakeSlackClient();
        var notifier = Build(fake);

        Assert.True(await notifier.PostAsync(SlackChannelKind.Forge, "hi", CancellationToken.None));

        Assert.Single(fake.Posts);
        Assert.Equal("id-forge-errors", fake.Posts[0].Channel);
        Assert.Equal("hi", fake.Posts[0].Text);
        // Initialization resolved all configured routes once (forge/stack/systems/server).
        Assert.Equal(4, fake.Ensured.Count);

        // A second post reuses the cache  -  no further channel resolution.
        Assert.True(await notifier.PostAsync(SlackChannelKind.Forge, "again", CancellationToken.None));
        Assert.Equal(4, fake.Ensured.Count);
        Assert.Equal(2, fake.Posts.Count);
    }

    [Fact]
    public async Task Disabled_PostsNothing()
    {
        var fake = new FakeSlackClient(enabled: false);
        var notifier = Build(fake);

        Assert.False(await notifier.PostAsync(SlackChannelKind.Stack, "x", CancellationToken.None));
        Assert.Empty(fake.Posts);
        Assert.Empty(fake.Ensured);
    }
}
