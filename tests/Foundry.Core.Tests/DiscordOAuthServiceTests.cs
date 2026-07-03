using System.Net;
using Foundry.Core.Services.Discord;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The <see cref="DiscordOAuthService"/> exchange (Task 4): success yields a result with
/// <see cref="DiscordOAuthError.None"/>; each distinct failure path maps to a precise error (missing secret,
/// token-exchange / redirect-uri mismatch, identity lookup) so the controller can show a clear user message
/// and log an actionable admin diagnostic.
/// </summary>
public class DiscordOAuthServiceTests
{
    private const string SecretVar = "DISCORD_TEST_CLIENT_SECRET";

    private static DiscordOAuthService Build(
        Func<HttpRequestMessage, int, HttpResponseMessage> responder, bool setSecret = true)
    {
        Environment.SetEnvironmentVariable(SecretVar, setSecret ? "test-secret" : null);
        var opts = new DiscordOptions
        {
            Enabled = true,
            ClientId = "client-1",
            ClientSecretEnvVar = SecretVar,
            ApiBaseUrl = "https://discord.test/api/",
            GuildId = "999",
        };
        var handler = new RecordingHttpHandler(responder);
        return new DiscordOAuthService(
            new SingleClientFactory(handler), new StaticOptionsMonitor<DiscordOptions>(opts),
            new TestSecretResolver(),
            NullLogger<DiscordOAuthService>.Instance);
    }

    [Fact]
    public async Task MissingSecret_ReturnsMissingClientSecret()
    {
        var svc = Build((_, _) => TestHttp.Json(HttpStatusCode.OK, "{}"), setSecret: false);

        var ex = await svc.ExchangeCodeAsync("code", "https://x/discord/callback", CancellationToken.None);

        Assert.Null(ex.Result);
        Assert.Equal(DiscordOAuthError.MissingClientSecret, ex.Error);
    }

    [Fact]
    public async Task TokenExchange400_ReturnsTokenExchangeFailed_WithRedirectUriInDiagnostic()
    {
        // First call (oauth2/token) returns 400  -  the redirect_uri mismatch case.
        var svc = Build((_, _) => TestHttp.Json(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}"));

        var ex = await svc.ExchangeCodeAsync("code", "https://x/discord/callback", CancellationToken.None);

        Assert.Null(ex.Result);
        Assert.Equal(DiscordOAuthError.TokenExchangeFailed, ex.Error);
        Assert.Contains("https://x/discord/callback", ex.Diagnostic);
    }

    [Fact]
    public async Task IdentityLookupFails_ReturnsIdentityLookupFailed()
    {
        // token OK, users/@me rejected.
        var svc = Build((req, _) => req.RequestUri!.ToString().EndsWith("oauth2/token")
            ? TestHttp.Json(HttpStatusCode.OK, "{\"access_token\":\"at\"}")
            : TestHttp.Json(HttpStatusCode.Unauthorized, "{}"));

        var ex = await svc.ExchangeCodeAsync("code", "https://x/discord/callback", CancellationToken.None);

        Assert.Null(ex.Result);
        Assert.Equal(DiscordOAuthError.IdentityLookupFailed, ex.Error);
    }

    [Fact]
    public async Task Success_ReturnsResult_WithNoError()
    {
        var svc = Build((req, _) => req.RequestUri!.ToString().EndsWith("oauth2/token")
            ? TestHttp.Json(HttpStatusCode.OK, "{\"access_token\":\"at\"}")
            : TestHttp.Json(HttpStatusCode.OK, "{\"id\":\"12345\",\"username\":\"alice\"}"));

        var ex = await svc.ExchangeCodeAsync("code", "https://x/discord/callback", CancellationToken.None);

        Assert.Equal(DiscordOAuthError.None, ex.Error);
        Assert.NotNull(ex.Result);
        Assert.Equal("12345", ex.Result!.DiscordUserId);
        Assert.Equal("alice", ex.Result.Username);
    }
}
