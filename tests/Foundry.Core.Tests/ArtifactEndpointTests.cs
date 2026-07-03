using System.Text;
using Foundry.Core.Services.Build.Cloud;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;

namespace Foundry.Core.Tests;

/// <summary>
/// The artifact-serving endpoint (<see cref="ArtifactEndpoint"/>). Verifies it 401s without a valid signed
/// token, 404s when the artifact file is absent (even with a valid token), and 200-streams the file when both
/// the token validates and the file is present. Uses a temp artifacts directory + a real signer so the
/// token round-trips end to end.
/// </summary>
public sealed class ArtifactEndpointTests : IDisposable
{
    private readonly string _envVar = "FORGE_ARTIFACT_SIGNING_KEY_TEST_" + Guid.NewGuid().ToString("N");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "foundry-artifacts-" + Guid.NewGuid().ToString("N"));

    public ArtifactEndpointTests()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable(
            _envVar, Convert.ToBase64String(Encoding.UTF8.GetBytes("a-32-byte-signing-key-for-tests!")));
    }

    /// <summary>A minimal IWebHostEnvironment whose content root is the temp artifacts parent.</summary>
    private sealed class FakeEnv(string contentRoot) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = contentRoot;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "Foundry.Core.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = contentRoot;
        public string EnvironmentName { get; set; } = "Test";
    }

    private (ArtifactEndpoint endpoint, IArtifactUrlSigner signer) NewEndpoint()
    {
        var opts = new StaticOptionsMonitor<ArtifactOptions>(new ArtifactOptions
        {
            Directory = _dir, // absolute => used as-is
            SigningKeyEnvVar = _envVar,
            TtlMinutes = 15,
        });
        var signer = new ArtifactUrlSigner(opts, new TestSecretResolver(), TimeProvider.System);
        var endpoint = new ArtifactEndpoint(
            signer, opts, new FakeEnv(_dir), NullLogger<ArtifactEndpoint>.Instance);
        return (endpoint, signer);
    }

    private static DefaultHttpContext NewContext(string? bearer)
    {
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();
        if (bearer is not null)
        {
            ctx.Request.Headers.Authorization = new StringValues("Bearer " + bearer);
        }
        return ctx;
    }

    [Fact]
    public async Task No_Token_Returns_401()
    {
        var (endpoint, _) = NewEndpoint();
        var ctx = NewContext(bearer: null);

        await endpoint.HandleAsync(ctx, "forge-agent");

        Assert.Equal(StatusCodes.Status401Unauthorized, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task Bad_Token_Returns_401()
    {
        var (endpoint, _) = NewEndpoint();
        var ctx = NewContext(bearer: "1.abc.def");

        await endpoint.HandleAsync(ctx, "forge-agent");

        Assert.Equal(StatusCodes.Status401Unauthorized, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task Valid_Token_But_Missing_File_Returns_404()
    {
        var (endpoint, signer) = NewEndpoint();
        var minted = signer.Mint("forge-agent", "https://portal.example");
        Assert.NotNull(minted);

        var ctx = NewContext(bearer: minted!.Token);
        await endpoint.HandleAsync(ctx, "forge-agent");

        // Token is valid, but no forge-agent/forge-agent file exists in the temp dir.
        Assert.Equal(StatusCodes.Status404NotFound, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task Valid_Token_And_Present_File_Streams_200()
    {
        var (endpoint, signer) = NewEndpoint();

        // Stage the artifact file the resolver maps "forge-agent" to.
        var agentDir = Path.Combine(_dir, "forge-agent");
        Directory.CreateDirectory(agentDir);
        var payload = Encoding.UTF8.GetBytes("fake-self-contained-binary");
        await File.WriteAllBytesAsync(Path.Combine(agentDir, "forge-agent"), payload);

        var minted = signer.Mint("forge-agent", "https://portal.example");
        Assert.NotNull(minted);

        var ctx = NewContext(bearer: minted!.Token);
        await endpoint.HandleAsync(ctx, "forge-agent");

        Assert.Equal(StatusCodes.Status200OK, ctx.Response.StatusCode);
        ctx.Response.Body.Position = 0;
        var served = new MemoryStream();
        await ctx.Response.Body.CopyToAsync(served);
        Assert.Equal(payload, served.ToArray());
    }

    [Fact]
    public async Task Path_Traversal_Name_Returns_404_Even_With_Valid_Token()
    {
        var (endpoint, signer) = NewEndpoint();
        // Mint a token for the traversal name so token validation passes; resolution must still refuse it.
        var minted = signer.Mint("../secrets", "https://portal.example");
        Assert.NotNull(minted);

        var ctx = NewContext(bearer: minted!.Token);
        await endpoint.HandleAsync(ctx, "../secrets");

        Assert.Equal(StatusCodes.Status404NotFound, ctx.Response.StatusCode);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_envVar, null);
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best-effort temp cleanup */ }
        catch (UnauthorizedAccessException) { /* best-effort temp cleanup */ }
    }
}
