using System;
using System.Numerics;
using System.Text;
using CoinCreators.Algorithms;
using Xunit;

namespace CoinCreators.Genesis.Tests;

/// <summary>
/// Defensive-coding tests for the genesis core: every guard added in the hardening pass should
/// reject malformed input fast and clearly, while the golden-vector tests (separate file) prove
/// the correct path is byte-for-byte unchanged. These two suites together are the contract: fail
/// loudly on bad input, never alter output for good input.
/// </summary>
public sealed class GenesisHardeningTests
{
    // A valid 65-byte uncompressed genesis pubkey (Bitcoin's own), reused across the cases below.
    private const string GenesisPubKeyHex =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb6" +
        "49f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    private static byte[] ValidPubKey() => Convert.FromHexString(GenesisPubKeyHex);

    private static GenesisParameters ValidParams() => new(
        TimestampMessage: "Some Headline 01/Jan/2026",
        OutputPubKey: ValidPubKey(),
        RewardSatoshis: 50L * 100_000_000L,
        Time: 1_700_000_000u,
        Bits: 0x1d00ffffu,
        Version: 1);

    // ---- GenesisParameters validation ---------------------------------------------------------

    [Fact]
    public void valid_parameters_construct_without_throwing()
    {
        GenesisParameters p = ValidParams();
        Assert.Equal(65, p.OutputPubKey.Length);
    }

    [Fact]
    public void null_timestamp_message_throws()
    {
        Assert.Throws<ArgumentNullException>(() => new GenesisParameters(
            TimestampMessage: null!,
            OutputPubKey: ValidPubKey(),
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1));
    }

    [Fact]
    public void empty_timestamp_message_throws()
    {
        Assert.Throws<ArgumentException>(() => new GenesisParameters(
            TimestampMessage: string.Empty,
            OutputPubKey: ValidPubKey(),
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1));
    }

    [Fact]
    public void overlong_timestamp_message_throws()
    {
        string tooLong = new('x', GenesisParameters.MaxTimestampMessageBytes + 1);
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new GenesisParameters(
            TimestampMessage: tooLong,
            OutputPubKey: ValidPubKey(),
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1));
        Assert.Equal("TimestampMessage", ex.ParamName);
    }

    [Fact]
    public void timestamp_message_at_the_limit_is_allowed()
    {
        string atLimit = new('x', GenesisParameters.MaxTimestampMessageBytes);
        GenesisParameters p = new(
            TimestampMessage: atLimit,
            OutputPubKey: ValidPubKey(),
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1);
        Assert.Equal(GenesisParameters.MaxTimestampMessageBytes, Encoding.ASCII.GetByteCount(p.TimestampMessage));
    }

    [Fact]
    public void null_output_pubkey_throws()
    {
        Assert.Throws<ArgumentNullException>(() => new GenesisParameters(
            TimestampMessage: "ok",
            OutputPubKey: null!,
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1));
    }

    [Fact]
    public void empty_output_pubkey_throws()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new GenesisParameters(
            TimestampMessage: "ok",
            OutputPubKey: [],
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1));
        Assert.Equal("OutputPubKey", ex.ParamName);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    [InlineData(34)]
    [InlineData(64)]
    [InlineData(66)]
    public void wrong_length_output_pubkey_throws(int length)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new GenesisParameters(
            TimestampMessage: "ok",
            OutputPubKey: new byte[length],
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1));
        Assert.Equal("OutputPubKey", ex.ParamName);
    }

    [Theory]
    [InlineData(GenesisParameters.CompressedPubKeyBytes)]
    [InlineData(GenesisParameters.UncompressedPubKeyBytes)]
    public void sane_length_output_pubkey_is_allowed(int length)
    {
        GenesisParameters p = new(
            TimestampMessage: "ok",
            OutputPubKey: new byte[length],
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1);
        Assert.Equal(length, p.OutputPubKey.Length);
    }

    [Fact]
    public void negative_reward_throws()
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new GenesisParameters(
            TimestampMessage: "ok",
            OutputPubKey: ValidPubKey(),
            RewardSatoshis: -1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1));
        Assert.Equal("RewardSatoshis", ex.ParamName);
    }

    [Fact]
    public void reward_above_max_money_throws()
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new GenesisParameters(
            TimestampMessage: "ok",
            OutputPubKey: ValidPubKey(),
            RewardSatoshis: GenesisParameters.MaxMoneySatoshis + 1,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1));
        Assert.Equal("RewardSatoshis", ex.ParamName);
    }

    [Fact]
    public void zero_reward_is_allowed()
    {
        GenesisParameters p = new(
            TimestampMessage: "ok",
            OutputPubKey: ValidPubKey(),
            RewardSatoshis: 0,
            Time: 1u,
            Bits: 0x1d00ffffu,
            Version: 1);
        Assert.Equal(0, p.RewardSatoshis);
    }

    [Fact]
    public void zero_bits_throws()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new GenesisParameters(
            TimestampMessage: "ok",
            OutputPubKey: ValidPubKey(),
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0u,
            Version: 1));
        Assert.Equal("Bits", ex.ParamName);
    }

    [Fact]
    public void with_expression_revalidates()
    {
        // Records copy through the same constructor, so a `with` that introduces a bad value
        // must still be rejected — proving the guard cannot be bypassed.
        GenesisParameters p = ValidParams();
        Assert.Throws<ArgumentOutOfRangeException>(() => p with { RewardSatoshis = -5 });
    }

    // ---- CompactToTarget guards ---------------------------------------------------------------

    [Fact]
    public void compact_target_zero_bits_throws()
    {
        // 0x00000000 has both a zero exponent and a zero mantissa -> unsatisfiable target.
        Assert.Throws<ArgumentException>(() => GenesisMiner.CompactToTarget(0u));
    }

    [Fact]
    public void compact_target_zero_mantissa_throws()
    {
        // Non-zero exponent but zero mantissa still yields a zero target.
        Assert.Throws<ArgumentException>(() => GenesisMiner.CompactToTarget(0x1d000000u));
    }

    [Fact]
    public void compact_target_overflowing_exponent_throws()
    {
        // Exponent 0xFF (255) would shift far past a 256-bit target.
        Assert.Throws<ArgumentException>(() => GenesisMiner.CompactToTarget(0xFF00ffffu));
    }

    [Fact]
    public void compact_target_regtest_bits_still_expand()
    {
        // Sanity: the regtest powLimit (exponent 0x20, the boundary case) must still expand.
        BigInteger t = GenesisMiner.CompactToTarget(0x207fffffu);
        Assert.True(t > BigInteger.Zero);
    }

    // ---- ToDisplayHex length guard ------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(33)]
    [InlineData(64)]
    public void display_hex_rejects_non_32_byte_input(int length)
    {
        Assert.Throws<ArgumentException>(() => GenesisBuilder.ToDisplayHex(new byte[length]));
    }

    [Fact]
    public void display_hex_accepts_32_bytes_and_reverses()
    {
        byte[] internalBytes = new byte[32];
        internalBytes[0] = 0xAB; // first internal byte -> last display byte
        string hex = GenesisBuilder.ToDisplayHex(internalBytes);
        Assert.Equal(64, hex.Length);
        Assert.EndsWith("ab", hex, StringComparison.Ordinal);
    }

    // ---- BuildHeader length guard (unchanged behavior, re-asserted) ---------------------------

    [Fact]
    public void build_header_rejects_non_32_byte_merkle()
    {
        GenesisParameters p = ValidParams();
        Assert.Throws<ArgumentException>(() => GenesisBuilder.BuildHeader(p, new byte[31], 0u));
    }

    // ---- Mine guard against an unsatisfiable target -------------------------------------------

    [Fact]
    public void mine_rejects_zero_target_before_searching()
    {
        // Bits is guarded at construction, so reach the miner's own target guard via a value that
        // constructs (non-zero Bits) but whose mantissa is zero -> zero target.
        GenesisParameters p = new(
            TimestampMessage: "ok",
            OutputPubKey: ValidPubKey(),
            RewardSatoshis: 1,
            Time: 1u,
            Bits: 0x1d000000u,
            Version: 1);
        var algo = new Sha256dAlgorithm();
        Assert.Throws<ArgumentException>(() => GenesisMiner.Mine(p, algo));
    }

    [Fact]
    public void mine_null_args_throw()
    {
        var algo = new Sha256dAlgorithm();
        Assert.Throws<ArgumentNullException>(() => GenesisMiner.Mine(null!, algo));
        Assert.Throws<ArgumentNullException>(() => GenesisMiner.Mine(ValidParams(), null!));
    }

    // ---- Sha256dAlgorithm.Hash header-length guard --------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(79)]
    [InlineData(81)]
    public void hash_rejects_non_80_byte_header(int length)
    {
        var algo = new Sha256dAlgorithm();
        Assert.Throws<ArgumentException>(() => algo.Hash(new byte[length]));
    }

    [Fact]
    public void hash_accepts_80_byte_header()
    {
        var algo = new Sha256dAlgorithm();
        byte[] digest = algo.Hash(new byte[80]);
        Assert.Equal(32, digest.Length);
    }

    // ---- SHA-256d known-answer (independent of the genesis path) ------------------------------

    [Theory]
    // Standard, widely published double-SHA-256 known-answer vectors.
    [InlineData("", "5df6e0e2761359d30a8275058e299fcc0381534545f55cf43e41983f5d4c9456")]
    [InlineData("abc", "4f8b42c22dd3729b519ba6f68d2da7cc5b2d606d05daed5ad5128cc03e6c6358")]
    [InlineData("hello", "9595c9df90075148eb06860365df33584b75bff782a510c6cd4883a419833d50")]
    public void double_sha256_matches_known_answers(string ascii, string expectedHex)
    {
        byte[] digest = Sha256dAlgorithm.DoubleSha256(Encoding.ASCII.GetBytes(ascii));
        Assert.Equal(expectedHex, Convert.ToHexStringLower(digest));
    }
}
