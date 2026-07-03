using System.Text;
using Foundry.Core.Services.Build.Cloud;

namespace Foundry.Core.Tests;

/// <summary>
/// The short-lived HMAC-signed artifact URL minting/validation (<see cref="ArtifactUrlSigner"/>). Verifies
/// the mint->validate round-trip, that an expired token is rejected, and that a tampered name/expiry breaks
/// the signature. The signing key is resolved from the env var NAMED in <see cref="ArtifactOptions"/>; the
/// tests set/clear a unique env var around each case.
/// </summary>
public sealed class ArtifactUrlSignerTests : IDisposable
{
    private readonly string _envVar = "FORGE_ARTIFACT_SIGNING_KEY_TEST_" + Guid.NewGuid().ToString("N");

    /// <summary>A mutable test clock so expiry can be advanced deterministically.</summary>
    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private ArtifactUrlSigner NewSigner(MutableClock clock, int ttlMinutes = 15)
        => new(
            new StaticOptionsMonitor<ArtifactOptions>(new ArtifactOptions
            {
                SigningKeyEnvVar = _envVar,
                TtlMinutes = ttlMinutes,
            }),
            new TestSecretResolver(),
            clock);

    private void SetKey()
        => Environment.SetEnvironmentVariable(
            _envVar, Convert.ToBase64String(Encoding.UTF8.GetBytes("a-32-byte-signing-key-for-tests!")));

    [Fact]
    public void Mint_Then_Validate_RoundTrips()
    {
        SetKey();
        var clock = new MutableClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var signer = NewSigner(clock);

        var minted = signer.Mint("forge-agent", "https://portal.example");

        Assert.NotNull(minted);
        Assert.Equal("https://portal.example/forge/artifacts/forge-agent", minted!.Url);
        Assert.Equal(ArtifactTokenError.None, signer.Validate("forge-agent", minted.Token));
    }

    [Fact]
    public void NoKey_FailsClosed_On_Mint_And_Validate()
    {
        Environment.SetEnvironmentVariable(_envVar, null);
        var clock = new MutableClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var signer = NewSigner(clock);

        Assert.Null(signer.Mint("forge-agent", "https://portal.example"));
        Assert.Equal(ArtifactTokenError.NoKey, signer.Validate("forge-agent", "1.abc.def"));
    }

    [Fact]
    public void Expired_Token_Is_Rejected()
    {
        SetKey();
        var clock = new MutableClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var signer = NewSigner(clock, ttlMinutes: 15);

        var minted = signer.Mint("forge-agent", "https://portal.example");
        Assert.NotNull(minted);

        // Advance past the TTL  -  the same token must now fail as expired.
        clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Equal(ArtifactTokenError.Expired, signer.Validate("forge-agent", minted!.Token));
    }

    [Fact]
    public void Tampered_Name_Breaks_Signature()
    {
        SetKey();
        var clock = new MutableClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var signer = NewSigner(clock);

        var minted = signer.Mint("forge-agent", "https://portal.example");
        Assert.NotNull(minted);

        // A token minted for "forge-agent" must not validate for a different artifact name.
        Assert.Equal(ArtifactTokenError.BadSignature, signer.Validate("base-bundle/all", minted!.Token));
    }

    [Fact]
    public void Tampered_Expiry_Breaks_Signature()
    {
        SetKey();
        var clock = new MutableClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var signer = NewSigner(clock);

        var minted = signer.Mint("forge-agent", "https://portal.example");
        Assert.NotNull(minted);

        // Rewrite the expiry field to a far-future value but keep the original nonce + signature.
        var parts = minted!.Token.Split('.');
        var futureExpiry = clock.GetUtcNow().AddYears(1).ToUnixTimeSeconds();
        var tampered = $"{futureExpiry}.{parts[1]}.{parts[2]}";

        Assert.Equal(ArtifactTokenError.BadSignature, signer.Validate("forge-agent", tampered));
    }

    [Fact]
    public void Malformed_Token_Is_Rejected()
    {
        SetKey();
        var clock = new MutableClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var signer = NewSigner(clock);

        Assert.Equal(ArtifactTokenError.Malformed, signer.Validate("forge-agent", "not-a-token"));
        Assert.Equal(ArtifactTokenError.Malformed, signer.Validate("forge-agent", null));
    }

    public void Dispose() => Environment.SetEnvironmentVariable(_envVar, null);
}
