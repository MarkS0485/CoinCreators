using Foundry.Core.Models;
using Foundry.Core.Services.Build.Icons;
using Foundry.Core.Services.Payments;

namespace Foundry.Core.Tests;

/// <summary>
/// Correctness tests for the production-hardening additions: the bech32/bech32m address checksum
/// validator (real BIP173/BIP350 vectors), the payment underpayment-tolerance math, and the icon
/// upload validation + Windows/macOS container builders.
/// </summary>
public sealed class PaymentAndIconTests
{
    // ---- bech32 / bech32m address validation (BtcAddress.IsPlausible) ----

    [Theory]
    [InlineData("bc1qw508d6qejxtdg4y5r3zarvary0c5xw7kv8f3t4")]                                  // P2WPKH (BIP173)
    [InlineData("bc1qrp33g0q5c5txsp9arysrx4k6zdkfs4nce4xj0gdcccefvpysxf3qccfmv3")]              // P2WSH (BIP173)
    [InlineData("bc1p0xlxvlhemja6c4dqv22uapctqupfhlxm9h8z3k2e72q4k9hcz7vqzk5jj0")]              // P2TR taproot (BIP350, bech32m)
    public void Bitcoin_addresses_with_valid_checksums_pass(string address)
        => Assert.True(BtcAddress.IsPlausible(address, PaymentCoin.Bitcoin));

    [Theory]
    [InlineData("bc1qw508d6qejxtdg4y5r3zarvary0c5xw7kv8f3t5")]   // last char tampered -> bad checksum
    [InlineData("bc1qw508d6qejxtdg4y5r3zarvary0c5xw7kv8f3T4")]   // mixed case -> invalid per BIP173
    [InlineData("bc1qrp33g0q5c5txsp9arysrx4k6zdkfs4nce4xj0gdcccefvpysxf3qccfmv3")]              // valid BTC...
    public void Tampered_or_mixedcase_or_wrong_coin_fail(string address)
    {
        // The first two are genuinely invalid; the third is a valid BTC address but rejected for LTC.
        if (address.StartsWith("bc1qrp33", System.StringComparison.Ordinal))
        {
            Assert.False(BtcAddress.IsPlausible(address, PaymentCoin.Litecoin)); // right format, wrong HRP
        }
        else
        {
            Assert.False(BtcAddress.IsPlausible(address, PaymentCoin.Bitcoin));
        }
    }

    [Fact]
    public void Placeholder_addresses_are_rejected()
        => Assert.False(BtcAddress.IsPlausible("REPLACE_WITH_A_REAL_BTC_ADDRESS", PaymentCoin.Bitcoin));

    // ---- underpayment tolerance (PaymentsOptions.MinAcceptableSatoshis) ----

    [Fact]
    public void Tolerance_accepts_a_few_sats_short_on_a_realistic_order()
    {
        var opts = new PaymentsOptions { UnderpaymentToleranceSatoshis = 2000, UnderpaymentTolerancePercent = 1m };
        const long expected = 50_000_000; // 0.5 BTC
        var min = opts.MinAcceptableSatoshis(expected);
        Assert.True(min <= expected - 5);          // 5 sats short clears
        Assert.Equal(expected - 500_000, min);     // 1% of 50,000,000 dominates the 2000 floor
    }

    [Fact]
    public void Tolerance_floor_applies_to_small_orders()
    {
        var opts = new PaymentsOptions { UnderpaymentToleranceSatoshis = 2000, UnderpaymentTolerancePercent = 1m };
        Assert.Equal(8000, opts.MinAcceptableSatoshis(10_000)); // max(2000, 100) = 2000 floor
    }

    [Fact]
    public void Zero_tolerance_requires_the_exact_amount()
    {
        var opts = new PaymentsOptions { UnderpaymentToleranceSatoshis = 0, UnderpaymentTolerancePercent = 0m };
        Assert.Equal(1_000_000, opts.MinAcceptableSatoshis(1_000_000));
    }

    // ---- icon validation ----

    [Fact]
    public void Valid_png_of_exact_size_passes_validation()
        => Assert.Null(IconValidation.ValidatePng(FakePng(32, 32), 32));

    [Theory]
    [InlineData(16, 32)]   // wrong size
    [InlineData(32, 16)]   // wrong size
    public void Png_of_wrong_size_is_rejected(int actual, int expected)
        => Assert.NotNull(IconValidation.ValidatePng(FakePng(actual, actual), expected));

    [Fact]
    public void Non_png_is_rejected()
        => Assert.NotNull(IconValidation.ValidatePng([0x42, 0x4D, 0x00, 0x00, 0x00, 0x00, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 32));

    [Fact]
    public void Non_square_png_is_rejected()
        => Assert.NotNull(IconValidation.ValidatePng(FakePng(32, 16), 32));

    // ---- icon containers ----

    [Fact]
    public void Ico_has_the_correct_header_and_entry_count()
    {
        var png16 = FakePng(16, 16);
        var png32 = FakePng(32, 32);
        var ico = IconContainerBuilder.BuildIco(new SortedDictionary<int, byte[]> { [16] = png16, [32] = png32 });
        // ICONDIR: reserved=0, type=1, count=2 (little-endian).
        Assert.Equal(0, ico[0]); Assert.Equal(0, ico[1]);
        Assert.Equal(1, ico[2]); Assert.Equal(0, ico[3]);
        Assert.Equal(2, ico[4]); Assert.Equal(0, ico[5]);
        // The packed PNG payloads are present after the header + directory.
        Assert.True(ico.Length > 6 + (2 * 16) + png16.Length);
    }

    [Fact]
    public void Icns_starts_with_the_icns_magic()
    {
        var icns = IconContainerBuilder.BuildIcns(new SortedDictionary<int, byte[]> { [16] = FakePng(16, 16), [128] = FakePng(128, 128) });
        Assert.Equal((byte)'i', icns[0]);
        Assert.Equal((byte)'c', icns[1]);
        Assert.Equal((byte)'n', icns[2]);
        Assert.Equal((byte)'s', icns[3]);
        // Declared length (big-endian, bytes 4..7) equals the actual file length.
        var declared = (icns[4] << 24) | (icns[5] << 16) | (icns[6] << 8) | icns[7];
        Assert.Equal(icns.Length, declared);
    }

    /// <summary>A minimal PNG: 8-byte signature + an IHDR chunk carrying the width/height the validator reads.</summary>
    private static byte[] FakePng(int width, int height)
    {
        var b = new byte[33];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(b, 0);
        // IHDR length (13) at 8..11
        b[8] = 0; b[9] = 0; b[10] = 0; b[11] = 13;
        b[12] = (byte)'I'; b[13] = (byte)'H'; b[14] = (byte)'D'; b[15] = (byte)'R';
        b[16] = (byte)(width >> 24); b[17] = (byte)(width >> 16); b[18] = (byte)(width >> 8); b[19] = (byte)width;
        b[20] = (byte)(height >> 24); b[21] = (byte)(height >> 16); b[22] = (byte)(height >> 8); b[23] = (byte)height;
        return b;
    }
}
