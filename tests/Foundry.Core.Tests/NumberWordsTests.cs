using Foundry.Core.Infrastructure;

namespace Foundry.Core.Tests;

/// <summary>
/// Verifies <see cref="NumberWords.Abbreviate"/> renders large integers as short-scale words for the
/// tight Matrix cells (e.g. the ~2.1 quadrillion-satoshi max-supply bound) while leaving small numbers plain.
/// </summary>
public class NumberWordsTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(42, "42")]
    [InlineData(999, "999")]
    [InlineData(-7, "-7")]
    public void SmallNumbers_AreReturnedPlain(long value, string expected)
    {
        Assert.Equal(expected, NumberWords.Abbreviate(value));
    }

    [Theory]
    [InlineData(1_000, "1 thousand")]
    [InlineData(100_000_000, "100 million")]            // 1 coin in satoshis
    [InlineData(2_100_000_000_000_000, "2.1 quadrillion")] // max money in satoshis (21M coins)
    [InlineData(1_000_000_000, "1 billion")]
    [InlineData(1_500_000, "1.5 million")]
    [InlineData(2_000_000_000_000_000_000, "2 quintillion")]
    public void LargeNumbers_AreAbbreviatedToWords(long value, string expected)
    {
        Assert.Equal(expected, NumberWords.Abbreviate(value));
    }

    [Fact]
    public void RoundUp_TipsToNextScale()
    {
        // 999,999,999 rounds (1 dp) up past the billion boundary rather than reading "1000 million".
        Assert.Equal("1 billion", NumberWords.Abbreviate(999_999_999));
    }

    [Fact]
    public void NegativeLargeNumber_KeepsSign()
    {
        Assert.Equal("-2.1 quadrillion", NumberWords.Abbreviate(-2_100_000_000_000_000));
    }
}
