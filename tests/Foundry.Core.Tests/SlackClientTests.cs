using System.Net;
using System.Text.Json;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The <see cref="SlackClient"/>: verifies Bearer auth + body for <c>chat.postMessage</c>, that a logical
/// <c>ok:false</c> (HTTP 200) is treated as failure, the create->list fallback when a channel name is taken,
/// and the inert-by-default guard.
/// </summary>
public class SlackClientTests
{
    private const string TokenVar = "SLACK_TEST_TOKEN";

    private static (SlackClient client, RecordingHttpHandler handler) Build(
        Func<HttpRequestMessage, int, HttpResponseMessage> responder, bool enabled = true, bool setToken = true)
    {
        Environment.SetEnvironmentVariable(TokenVar, setToken ? "xoxb-test" : null);
        var opts = new SlackOptions
        {
            Enabled = enabled,
            TokenEnvVar = TokenVar,
            ApiBaseUrl = "https://slack.test/api/",
        };
        var handler = new RecordingHttpHandler(responder);
        var client = new SlackClient(
            new SingleClientFactory(handler), new StaticOptionsMonitor<SlackOptions>(opts),
            new TestSecretResolver(),
            NullLogger<SlackClient>.Instance);
        return (client, handler);
    }

    [Fact]
    public async Task PostMessage_SendsBearerAndChannelTextBody()
    {
        var (client, handler) = Build((_, _) => TestHttp.Json(HttpStatusCode.OK, "{\"ok\":true}"));

        var ok = await client.PostMessageAsync("C123", "hello", CancellationToken.None);

        Assert.True(ok);
        var req = handler.Requests[0];
        Assert.EndsWith("chat.postMessage", req.Url);
        Assert.Equal("Bearer xoxb-test", req.Auth);
        using var doc = JsonDocument.Parse(req.Body!);
        Assert.Equal("C123", doc.RootElement.GetProperty("channel").GetString());
        Assert.Equal("hello", doc.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task PostMessage_OkFalse_IsFailure()
    {
        var (client, _) = Build((_, _) => TestHttp.Json(HttpStatusCode.OK, "{\"ok\":false,\"error\":\"channel_not_found\"}"));

        var ok = await client.PostMessageAsync("C123", "hello", CancellationToken.None);

        Assert.False(ok);
    }

    [Fact]
    public async Task EnsureChannel_CreatesAndReturnsId()
    {
        var (client, handler) = Build((_, _) => TestHttp.Json(HttpStatusCode.OK, "{\"ok\":true,\"channel\":{\"id\":\"C999\"}}"));

        var id = await client.EnsureChannelAsync("forge-errors", autoCreate: true, CancellationToken.None);

        Assert.Equal("C999", id);
        Assert.EndsWith("conversations.create", handler.Requests[0].Url);
    }

    [Fact]
    public async Task EnsureChannel_NameTaken_FallsBackToLookup()
    {
        var (client, handler) = Build((req, _) =>
            req.RequestUri!.AbsolutePath.EndsWith("conversations.create", StringComparison.Ordinal)
                ? TestHttp.Json(HttpStatusCode.OK, "{\"ok\":false,\"error\":\"name_taken\"}")
                : TestHttp.Json(HttpStatusCode.OK,
                    "{\"ok\":true,\"channels\":[{\"id\":\"C111\",\"name\":\"other\"},{\"id\":\"C222\",\"name\":\"forge-errors\"}],\"response_metadata\":{\"next_cursor\":\"\"}}"));

        var id = await client.EnsureChannelAsync("forge-errors", autoCreate: true, CancellationToken.None);

        Assert.Equal("C222", id);
        Assert.Equal(2, handler.CallCount); // create (taken) -> list (found)
        Assert.Contains("conversations.list", handler.Requests[1].Url);
    }

    [Fact]
    public async Task Disabled_MakesNoHttpCall()
    {
        var (client, handler) = Build((_, _) => TestHttp.Json(HttpStatusCode.OK, "{\"ok\":true}"), enabled: false);

        var ok = await client.PostMessageAsync("C123", "x", CancellationToken.None);

        Assert.False(ok);
        Assert.False(client.Enabled);
        Assert.Empty(handler.Requests);
    }
}
