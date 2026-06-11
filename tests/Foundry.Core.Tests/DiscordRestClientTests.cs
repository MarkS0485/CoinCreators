using System.Net;
using System.Text.Json;
using Foundry.Core.Services.Discord;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The <see cref="DiscordRestClient"/>: verifies the channel-create permission overwrites + Bot auth header,
/// the grant/revoke/post endpoints, message truncation, the single bounded 429 retry, and the
/// inert-by-default guard (disabled ⇒ no HTTP).
/// </summary>
public class DiscordRestClientTests
{
    private const string TokenVar = "DISCORD_TEST_BOT_TOKEN";

    private static (DiscordRestClient client, RecordingHttpHandler handler) Build(
        Func<HttpRequestMessage, int, HttpResponseMessage> responder, bool enabled = true, bool setToken = true)
    {
        Environment.SetEnvironmentVariable(TokenVar, setToken ? "test-token" : null);
        var opts = new DiscordOptions
        {
            Enabled = enabled,
            BotTokenEnvVar = TokenVar,
            ApiBaseUrl = "https://discord.test/api/",
            GuildId = "999",
        };
        var handler = new RecordingHttpHandler(responder);
        var client = new DiscordRestClient(
            new SingleClientFactory(handler), new StaticOptionsMonitor<DiscordOptions>(opts),
            NullLogger<DiscordRestClient>.Instance);
        return (client, handler);
    }

    [Fact]
    public async Task CreateChannel_SendsBornPrivateOverwrites_AndBotAuth()
    {
        var (client, handler) = Build((_, _) => TestHttp.Json(HttpStatusCode.Created, "{\"id\":\"555\"}"));

        var id = await client.CreateCoinChannelAsync("btc-7", "777", CancellationToken.None);

        Assert.Equal("555", id);
        Assert.Single(handler.Requests);
        var req = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.EndsWith("guilds/999/channels", req.Url);
        Assert.Equal("Bot test-token", req.Auth);

        using var doc = JsonDocument.Parse(req.Body!);
        Assert.Equal("btc-7", doc.RootElement.GetProperty("name").GetString());
        var overwrites = doc.RootElement.GetProperty("permission_overwrites").EnumerateArray().ToList();
        // @everyone (id == guild id) denied VIEW_CHANNEL (1024).
        var everyone = overwrites.Single(o => o.GetProperty("id").GetString() == "999");
        Assert.Equal("1024", everyone.GetProperty("deny").GetString());
        // Owner allowed (VIEW | SEND | READ_HISTORY == 68608), type 1 (member).
        var owner = overwrites.Single(o => o.GetProperty("id").GetString() == "777");
        Assert.Equal(1, owner.GetProperty("type").GetInt32());
        Assert.Equal("68608", owner.GetProperty("allow").GetString());
    }

    [Fact]
    public async Task Disabled_MakesNoHttpCall()
    {
        var (client, handler) = Build((_, _) => TestHttp.Json(HttpStatusCode.OK, "{}"), enabled: false);

        var id = await client.CreateCoinChannelAsync("btc-7", "777", CancellationToken.None);

        Assert.Null(id);
        Assert.False(client.Enabled);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task RateLimited_RetriesOnceThenSucceeds()
    {
        var (client, handler) = Build((_, idx) => idx == 0
            ? TestHttp.Empty(HttpStatusCode.TooManyRequests) // no Retry-After ⇒ 1s default wait
            : TestHttp.Empty(HttpStatusCode.NoContent));

        var ok = await client.GrantUserChannelAccessAsync("123", "777", CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(2, handler.CallCount);
        Assert.All(handler.Requests, r => Assert.EndsWith("channels/123/permissions/777", r.Url));
        Assert.Equal(HttpMethod.Put, handler.Requests[0].Method);
    }

    [Fact]
    public async Task Revoke_IssuesDelete()
    {
        var (client, handler) = Build((_, _) => TestHttp.Empty(HttpStatusCode.NoContent));

        var ok = await client.RevokeUserChannelAccessAsync("123", "777", CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(HttpMethod.Delete, handler.Requests[0].Method);
        Assert.EndsWith("channels/123/permissions/777", handler.Requests[0].Url);
    }

    [Fact]
    public async Task PostMessage_TruncatesToDiscordLimit()
    {
        var (client, handler) = Build((_, _) => TestHttp.Json(HttpStatusCode.OK, "{\"id\":\"1\"}"));
        var huge = new string('x', 5000);

        var ok = await client.PostMessageAsync("123", huge, CancellationToken.None);

        Assert.True(ok);
        using var doc = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal(2000, doc.RootElement.GetProperty("content").GetString()!.Length);
    }

    [Fact]
    public async Task AddGuildMember_TreatsNoContentAsSuccess()
    {
        var (client, handler) = Build((_, _) => TestHttp.Empty(HttpStatusCode.NoContent));

        var ok = await client.AddGuildMemberAsync("777", "user-access-token", CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(HttpMethod.Put, handler.Requests[0].Method);
        Assert.EndsWith("guilds/999/members/777", handler.Requests[0].Url);
    }
}
