using CoinCreators.Core;
using Xunit;

namespace CoinCreators.Core.Tests;

public class AddressPrefixTests
{
    // Real, well-known version-byte -> leading-character facts from live chains. If the solver and
    // Base58Check agree with these, they agree with every deployed Bitcoin-family wallet.
    [Theory]
    [InlineData(0, '1')]    // Bitcoin P2PKH
    [InlineData(5, '3')]    // Bitcoin P2SH
    [InlineData(76, 'X')]   // Dash P2PKH
    [InlineData(30, 'D')]   // Dogecoin P2PKH
    [InlineData(48, 'L')]   // Litecoin P2PKH
    [InlineData(50, 'M')]   // Litecoin P2SH
    public void version_byte_yields_known_leading_char(int version, char expected)
    {
        Assert.Equal(expected, AddressPrefixSolver.StableLeadingChar((byte)version));
    }

    // A leading character maps to a *range* of version bytes (e.g. both 75 and 76 yield 'X'; Dash
    // picked 76). The solver returns the lowest byte in that range, so the contract is the round-trip:
    // the byte it returns must actually produce the requested character.
    [Theory]
    [InlineData('1')]
    [InlineData('3')]
    [InlineData('X')]
    [InlineData('D')]
    [InlineData('L')]
    [InlineData('M')]
    public void solve_round_trips(char leading)
    {
        AddressPrefixSolver.Solution s = AddressPrefixSolver.Solve(leading);
        Assert.True(s.Found, $"no stable version byte for '{leading}'");
        Assert.Equal(leading, AddressPrefixSolver.StableLeadingChar(s.VersionByte));
    }

    [Fact]
    public void solve_for_M_round_trips_to_M()
    {
        // The headline ask: "moon addresses should start with M".
        AddressPrefixSolver.Solution s = AddressPrefixSolver.Solve('M');
        Assert.True(s.Found);
        Assert.Equal('M', AddressPrefixSolver.StableLeadingChar(s.VersionByte));
    }

    [Fact]
    public void unsolvable_char_reports_not_found()
    {
        // '0', 'O', 'I', 'l' are not in the base58 alphabet, so no address can start with them.
        Assert.False(AddressPrefixSolver.Solve('0').Found);
        Assert.False(AddressPrefixSolver.Solve('O').Found);
        Assert.False(AddressPrefixSolver.Solve('I').Found);
        Assert.False(AddressPrefixSolver.Solve('l').Found);
    }

    [Fact]
    public void base58check_matches_a_known_bitcoin_address_prefix()
    {
        // Version 0 over an all-zero hash160 is the canonical "1111...". First char must be '1'.
        string addr = Base58Check.Encode(0x00, new byte[20]);
        Assert.StartsWith("1", addr);
    }
}
