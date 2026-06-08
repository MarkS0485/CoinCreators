using CoinCreators.Templates;
using Xunit;

namespace CoinCreators.Templates.Tests;

public sealed class PowLimitFormatterTests
{
    [Theory]
    // Bitcoin mainnet's compact bits expand to its well-known powLimit literal.
    [InlineData(0x1d00ffffu, "00000000ffff0000000000000000000000000000000000000000000000000000")]
    // The MVP demo difficulty.
    [InlineData(0x1e0ffff0u, "00000ffff0000000000000000000000000000000000000000000000000000000")]
    // Regtest difficulty.
    [InlineData(0x207fffffu, "7fffff0000000000000000000000000000000000000000000000000000000000")]
    public void expands_compact_bits_to_64_hex(uint bits, string expected)
    {
        Assert.Equal(expected, PowLimitFormatter.ToUint256Hex(bits));
        Assert.Equal(64, PowLimitFormatter.ToUint256Hex(bits).Length);
    }
}
