using System.Security.Cryptography;
using Forge.Protocol;
using Xunit;

namespace Forge.Protocol.Tests;

public sealed class EnvelopeTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    [Fact]
    public void SignedFrame_VerifiesWithTheSameKey()
    {
        var e = SignedEnvelope.Sign(Key, FrameKind.Job, "{\"x\":1}", nowUnix: 1_000);
        Assert.True(e.VerifyMac(Key));
    }

    [Fact]
    public void TamperedPayload_FailsVerification()
    {
        var e = SignedEnvelope.Sign(Key, FrameKind.Job, "{\"x\":1}", nowUnix: 1_000);
        var forged = e with { Payload = "{\"x\":2}" };
        Assert.False(forged.VerifyMac(Key));
    }

    [Fact]
    public void WrongKey_FailsVerification()
    {
        var e = SignedEnvelope.Sign(Key, FrameKind.Job, "{\"x\":1}", nowUnix: 1_000);
        Assert.False(e.VerifyMac(RandomNumberGenerator.GetBytes(32)));
    }

    [Fact]
    public void ChangedKind_FailsVerification()
    {
        var e = SignedEnvelope.Sign(Key, FrameKind.Job, "p", nowUnix: 1_000);
        Assert.False((e with { Kind = FrameKind.Result }).VerifyMac(Key));
    }

    [Fact]
    public void RoundTripsThroughJson()
    {
        var e = SignedEnvelope.Sign(Key, FrameKind.Log, ProtocolJson.Serialize(new LogFrame
        {
            JobId = "j1", Seq = 3, Stream = "stdout", Text = "building...",
        }), nowUnix: 42);

        string wire = ProtocolJson.Serialize(e);
        var back = ProtocolJson.Deserialize<SignedEnvelope>(wire);
        Assert.True(back.VerifyMac(Key));
        var log = ProtocolJson.Deserialize<LogFrame>(back.Payload);
        Assert.Equal("building...", log.Text);
    }
}

public sealed class ReplayGuardTests
{
    [Fact]
    public void FirstSighting_Accepts_ReplayRejected()
    {
        var g = new ReplayGuard(windowSeconds: 300);
        Assert.True(g.Accept("nonce-A", timestampUnix: 1_000, nowUnix: 1_000));
        Assert.False(g.Accept("nonce-A", timestampUnix: 1_000, nowUnix: 1_001)); // replay
    }

    [Fact]
    public void StaleTimestamp_Rejected()
    {
        var g = new ReplayGuard(windowSeconds: 60);
        Assert.False(g.Accept("nonce-B", timestampUnix: 1_000, nowUnix: 1_000 + 61));
        Assert.False(g.Accept("nonce-C", timestampUnix: 1_000, nowUnix: 1_000 - 61));
    }

    [Fact]
    public void DistinctNonces_BothAccepted()
    {
        var g = new ReplayGuard();
        Assert.True(g.Accept("n1", 5, 5));
        Assert.True(g.Accept("n2", 5, 5));
    }
}
