using System.Security.Cryptography;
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
/// Phase 1 cloud build-farm: the dynamic per-box <see cref="CloudAgentSecretStore"/>. Proves the
/// register -> resolve -> invalidate round trip, that the secret is encrypted at rest (the stored column is
/// never plaintext / never the base64 of the raw bytes), and that an unknown agent resolves to null
/// (the inert default that keeps the Forge Hello behaving exactly as today).
/// </summary>
public class CloudAgentSecretStoreTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;
    private readonly SettingsSecretProtector _protector;

    public CloudAgentSecretStoreTests()
    {
        // Shared in-memory SQLite (open connection keeps the schema alive for the test's lifetime).
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        _provider = services.BuildServiceProvider();

        using (var scope = _provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        }

        _protector = new SettingsSecretProtector(DataProtectionProvider.Create("Foundry.Core.Tests"));
    }

    private CloudAgentSecretStore NewStore()
        => new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _protector,
            NullLogger<CloudAgentSecretStore>.Instance);

    [Fact]
    public async Task Register_Then_Resolve_RoundTrips_TheSecret_And_AllowLists()
    {
        var store = NewStore();
        var secret = RandomNumberGenerator.GetBytes(32);

        await store.RegisterAsync("cloud-1", secret, new CloudAgentSecretMetadata(CloudBoxId: "vm-1"), CancellationToken.None);

        // Hot-path (cached) resolve.
        var cached = store.TryResolve("cloud-1");
        Assert.NotNull(cached);
        Assert.Equal(secret, cached!.Secret);
        Assert.Equal(["Build"], cached.AllowedVerbs);
        Assert.Equal(["*"], cached.AllowedBases);

        // Cold resolve from a FRESH store instance (decrypts from the DB, proving persistence).
        var cold = await NewStore().ResolveAsync("cloud-1", CancellationToken.None);
        Assert.NotNull(cold);
        Assert.Equal(secret, cold!.Secret);
    }

    [Fact]
    public async Task StoredSecret_Is_Encrypted_Not_Plaintext()
    {
        var store = NewStore();
        var secret = RandomNumberGenerator.GetBytes(32);
        var b64 = Convert.ToBase64String(secret);

        await store.RegisterAsync("cloud-2", secret, null, CancellationToken.None);

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.CloudAgentSecrets.AsNoTracking().SingleAsync(s => s.AgentId == "cloud-2");

        // The at-rest value must be ciphertext: neither the raw base64 nor the plaintext bytes appear.
        Assert.NotEqual(b64, row.ProtectedSecret);
        Assert.DoesNotContain(b64, row.ProtectedSecret);
        // And it must round-trip back through the protector to the original secret.
        Assert.Equal(secret, Convert.FromBase64String(_protector.Unprotect(row.ProtectedSecret)));
    }

    [Fact]
    public async Task Invalidate_Removes_From_Cache_And_Db()
    {
        var store = NewStore();
        await store.RegisterAsync("cloud-3", RandomNumberGenerator.GetBytes(32), null, CancellationToken.None);
        Assert.NotNull(store.TryResolve("cloud-3"));

        await store.InvalidateAsync("cloud-3", CancellationToken.None);

        Assert.Null(store.TryResolve("cloud-3"));
        Assert.Null(await store.ResolveAsync("cloud-3", CancellationToken.None));
        Assert.Null(await NewStore().ResolveAsync("cloud-3", CancellationToken.None));
    }

    [Fact]
    public async Task UnknownAgent_Resolves_To_Null()
    {
        var store = NewStore();
        Assert.Null(store.TryResolve("never-registered"));
        Assert.Null(await store.ResolveAsync("never-registered", CancellationToken.None));
    }

    [Fact]
    public async Task Register_RejectsShortSecret()
    {
        var store = NewStore();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.RegisterAsync("cloud-short", RandomNumberGenerator.GetBytes(16), null, CancellationToken.None));
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
