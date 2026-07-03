using System.Net;
using System.Text.Json;
using Foundry.Core.Services.Discord;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The <see cref="DiscordRestClient"/>: verifies the channel-create permission overwrites + Bot auth header,
/// the grant/revoke/post endpoints, message truncation, the single bounded 429 retry, and the
/// inert-by-default guard (disabled => no HTTP).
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
            new TestSecretResolver(),
            NullLogger<DiscordRestClient>.Instance);
        return (client, handler);
    }

    [Fact]
    public async Task CreateChannel_SendsBornPrivateOverwrites_UsingOrderRole_AndBotAuth()
    {
        // First call lists roles (for EnsureRole of CoinCreatorsDev)  -  return a matching dev role; second is
        // the channel create.
        var (client, handler) = Build((req, idx) =>
            req.Method == HttpMethod.Get && req.RequestUri!.ToString().EndsWith("guilds/999/roles")
                ? TestHttp.Json(HttpStatusCode.OK, "[{\"id\":\"42\",\"name\":\"CoinCreatorsDev\"}]")
                : TestHttp.Json(HttpStatusCode.Created, "{\"id\":\"555\"}"));

        var id = await client.CreateCoinChannelAsync("order-7", "777", CancellationToken.None);

        Assert.Equal("555", id);
        var createReq = handler.Requests.Single(r => r.Method == HttpMethod.Post && r.Url.EndsWith("guilds/999/channels"));
        Assert.Equal("Bot test-token", createReq.Auth);

        using var doc = JsonDocument.Parse(createReq.Body!);
        Assert.Equal("order-7", doc.RootElement.GetProperty("name").GetString());
        var overwrites = doc.RootElement.GetProperty("permission_overwrites").EnumerateArray().ToList();
        // @everyone (id == guild id) denied VIEW_CHANNEL (1024).
        var everyone = overwrites.Single(o => o.GetProperty("id").GetString() == "999");
        Assert.Equal("1024", everyone.GetProperty("deny").GetString());
        // The ORDER ROLE (id 777) is a ROLE overwrite (type 0) allowed VIEW | SEND | READ_HISTORY == 68608.
        var orderRole = overwrites.Single(o => o.GetProperty("id").GetString() == "777");
        Assert.Equal(0, orderRole.GetProperty("type").GetInt32());
        Assert.Equal("68608", orderRole.GetProperty("allow").GetString());
        // The CoinCreatorsDev role (resolved by name to id 42) is also allowed, so staff see every channel.
        var devRole = overwrites.Single(o => o.GetProperty("id").GetString() == "42");
        Assert.Equal("68608", devRole.GetProperty("allow").GetString());
    }

    [Fact]
    public async Task EnsureRole_FindsExistingByName_NoCreate()
    {
        var (client, handler) = Build((_, _) =>
            TestHttp.Json(HttpStatusCode.OK, "[{\"id\":\"10\",\"name\":\"other\"},{\"id\":\"20\",\"name\":\"CoinCreatorsDev\"}]"));

        var id = await client.EnsureRoleAsync("CoinCreatorsDev", CancellationToken.None);

        Assert.Equal("20", id);
        // Only the GET /roles list  -  no POST create, since a role by that name already exists.
        Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
    }

    [Fact]
    public async Task CreateRole_PostsZeroPermissionsRole()
    {
        var (client, handler) = Build((_, _) => TestHttp.Json(HttpStatusCode.Created, "{\"id\":\"role-9\"}"));

        var id = await client.CreateRoleAsync("order-7", CancellationToken.None);

        Assert.Equal("role-9", id);
        var req = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.EndsWith("guilds/999/roles", req.Url);
        using var doc = JsonDocument.Parse(req.Body!);
        Assert.Equal("order-7", doc.RootElement.GetProperty("name").GetString());
        Assert.Equal("0", doc.RootElement.GetProperty("permissions").GetString());
        Assert.False(doc.RootElement.GetProperty("mentionable").GetBoolean());
    }

    [Fact]
    public async Task AddMemberRole_PutsToMemberRolesEndpoint()
    {
        var (client, handler) = Build((_, _) => TestHttp.Empty(HttpStatusCode.NoContent));

        var ok = await client.AddMemberRoleAsync("777", "role-9", CancellationToken.None);

        Assert.True(ok);
        var req = handler.Requests.Single();
        Assert.Equal(HttpMethod.Put, req.Method);
        Assert.EndsWith("guilds/999/members/777/roles/role-9", req.Url);
    }

    [Fact]
    public async Task RemoveMemberRole_DeletesFromMemberRolesEndpoint()
    {
        var (client, handler) = Build((_, _) => TestHttp.Empty(HttpStatusCode.NoContent));

        var ok = await client.RemoveMemberRoleAsync("777", "role-9", CancellationToken.None);

        Assert.True(ok);
        var req = handler.Requests.Single();
        Assert.Equal(HttpMethod.Delete, req.Method);
        Assert.EndsWith("guilds/999/members/777/roles/role-9", req.Url);
    }

    [Fact]
    public async Task CreatePermanentInvite_ParsesCodeIntoUrl()
    {
        var (client, handler) = Build((_, _) => TestHttp.Json(HttpStatusCode.OK, "{\"code\":\"abc123\"}"));

        var url = await client.CreatePermanentInviteAsync("chan-1", CancellationToken.None);

        Assert.Equal("https://discord.gg/abc123", url);
        var req = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.EndsWith("channels/chan-1/invites", req.Url);
        using var doc = JsonDocument.Parse(req.Body!);
        // Permanent + unlimited.
        Assert.Equal(0, doc.RootElement.GetProperty("max_age").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("max_uses").GetInt32());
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
            ? TestHttp.Empty(HttpStatusCode.TooManyRequests) // no Retry-After => 1s default wait
            : TestHttp.Empty(HttpStatusCode.NoContent));

        var ok = await client.AddMemberRoleAsync("777", "role-9", CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(2, handler.CallCount);
        Assert.All(handler.Requests, r => Assert.EndsWith("guilds/999/members/777/roles/role-9", r.Url));
        Assert.Equal(HttpMethod.Put, handler.Requests[0].Method);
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
