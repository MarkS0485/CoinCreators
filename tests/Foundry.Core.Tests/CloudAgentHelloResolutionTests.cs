using System.Security.Cryptography;
using System.Text.Json;
using Forge.Protocol;
using Foundry.Core.Data;
using Foundry.Core.Services.Forge;
using Foundry.Core.Services.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// Phase 1 cloud build-farm: proves the Forge Hello authentication SEAM the channel endpoint relies on.
/// A cloud box mints a per-box secret in the dynamic <see cref="CloudAgentSecretStore"/> and signs its
/// Hello envelope with it; the resolved secret HMAC-verifies that envelope (the dynamic path
/// authenticates) WHILE the static <see cref="ForgeAgentOptions"/> does not know the agent at all (the
/// static path is untouched). Conversely a statically-configured agent is found by the static path and is
/// NOT shadowed by the dynamic store. This mirrors the resolve-then-VerifyMac flow in
/// <c>ForgeChannelEndpoint.AuthenticateHelloAsync</c> without standing up a live WebSocket.
/// </summary>
public class CloudAgentHelloResolutionTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;
    private readonly CloudAgentSecretStore _store;

    public CloudAgentHelloResolutionTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        _provider = services.BuildServiceProvider();
        using (var scope = _provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        }

        _store = new CloudAgentSecretStore(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            new SettingsSecretProtector(DataProtectionProvider.Create("Foundry.Core.Tests")),
            NullLogger<CloudAgentSecretStore>.Instance);
    }

    /// <summary>Sign a Hello envelope exactly as a real agent would (the body is <c>{agentId, verbs}</c>).</summary>
    private static SignedEnvelope SignHello(byte[] secret, string agentId, long nowUnix)
    {
        var payload = JsonSerializer.Serialize(new { agentId, verbs = new[] { "Build" } });
        return SignedEnvelope.Sign(secret, FrameKind.Hello, payload, nowUnix);
    }

    [Fact]
    public async Task DynamicAgent_Resolves_And_HmacVerifies_WhileStaticDoesNotKnowIt()
    {
        const string agentId = "cloud-ephemeral-1";
        var secret = RandomNumberGenerator.GetBytes(32);
        await _store.RegisterAsync(agentId, secret, null, CancellationToken.None);

        // The agent signs its Hello with the per-box secret.
        var envelope = SignHello(secret, agentId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        // Static path (the endpoint consults this FIRST) does not know the ephemeral agent.
        var staticOpts = new ForgeAgentOptions { Enabled = true };
        staticOpts.Agents.Add(new ForgeAgentConfig { AgentId = "norway-01", SecretEnvVar = "X", AllowedVerbs = ["Build"], AllowedBaseIds = ["*"] });
        Assert.Null(staticOpts.Find(agentId));

        // Dynamic path resolves the secret, and it HMAC-verifies the Hello envelope.
        var resolution = _store.TryResolve(agentId);
        Assert.NotNull(resolution);
        Assert.True(envelope.VerifyMac(resolution!.Secret));
        Assert.Contains("Build", resolution.AllowedVerbs);
    }

    [Fact]
    public async Task WrongSecret_DoesNotVerify()
    {
        const string agentId = "cloud-ephemeral-2";
        var realSecret = RandomNumberGenerator.GetBytes(32);
        await _store.RegisterAsync(agentId, realSecret, null, CancellationToken.None);

        // An envelope signed with a DIFFERENT secret must not verify against the resolved (real) one.
        var forged = SignHello(RandomNumberGenerator.GetBytes(32), agentId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var resolution = _store.TryResolve(agentId);

        Assert.NotNull(resolution);
        Assert.False(forged.VerifyMac(resolution!.Secret));
    }

    [Fact]
    public void StaticAgent_IsFoundByStaticPath_AndNotShadowedByEmptyDynamicStore()
    {
        var staticOpts = new ForgeAgentOptions { Enabled = true };
        staticOpts.Agents.Add(new ForgeAgentConfig { AgentId = "norway-01", SecretEnvVar = "X", AllowedVerbs = ["Build"], AllowedBaseIds = ["*"] });

        // Static lookup succeeds (the endpoint takes this path and never reaches the dynamic store).
        Assert.NotNull(staticOpts.Find("norway-01"));
        // The dynamic store is empty: it would not claim the static agent.
        Assert.Null(_store.TryResolve("norway-01"));
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
