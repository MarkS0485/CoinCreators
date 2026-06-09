using System.Linq;
using CoinCreators.Core;
using Xunit;

namespace CoinCreators.Core.Tests;

public class SeedNodeTests
{
    private const string Pub =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    // Recipe with the given seedNodes JSON fragment (e.g. ["1.2.3.4"]) on the main network.
    private static string Recipe(string mainSeeds) => $$"""
    {
      "schema": "coincreators-recipe/v1",
      "identity": { "name": "X", "ticker": "X", "pszTimestamp": "x", "genesisPubKeyHex": "{{Pub}}" },
      "base": "Bitcoin", "algorithm": "sha256d", "genesisRewardSatoshis": 5000000000,
      "networks": {
        "main":    { "nTime": 1, "nBits": "0x207fffff", "magicBytes": "00000000", "p2pPort": 1, "rpcPort": 2, "bech32Hrp": "x", "pubkeyAddressPrefix": 0, "scriptAddressPrefix": 5, "secretKeyPrefix": 128{{mainSeeds}} },
        "testnet": { "nTime": 1, "nBits": "0x207fffff", "magicBytes": "00000001", "p2pPort": 3, "rpcPort": 4, "bech32Hrp": "tx", "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239 },
        "regtest": { "nTime": 1, "nBits": "0x207fffff", "magicBytes": "00000002", "p2pPort": 5, "rpcPort": 6, "bech32Hrp": "rx", "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239 }
      }
    }
    """;

    [Fact]
    public void absent_seed_nodes_default_to_empty()
    {
        CoinSpec spec = RecipeLoader.Parse(Recipe(""));
        Assert.Empty(spec.Networks["main"].Seeds);
        Assert.Empty(RecipeValidator.Validate(spec));
    }

    [Fact]
    public void valid_seed_nodes_parse_and_validate()
    {
        CoinSpec spec = RecipeLoader.Parse(Recipe(
            ", \"seedNodes\": [ \"149.36.0.45\", \"seed.example.com\", \"149.36.0.45:9333\" ]"));

        System.Collections.Generic.IReadOnlyList<string> seeds = spec.Networks["main"].Seeds;
        Assert.Equal(3, seeds.Count);
        Assert.Equal("149.36.0.45", seeds[0]);
        Assert.Equal("seed.example.com", seeds[1]);
        Assert.Equal("149.36.0.45:9333", seeds[2]);
        Assert.Empty(RecipeValidator.Validate(spec));
    }

    [Fact]
    public void empty_seed_node_is_rejected()
    {
        CoinSpec spec = RecipeLoader.Parse(Recipe(", \"seedNodes\": [ \"  \" ]"));
        Assert.Contains(RecipeValidator.Validate(spec), d => d.Code == "networks.main.seedNodes[0]");
    }

    [Fact]
    public void out_of_range_seed_port_is_rejected()
    {
        CoinSpec spec = RecipeLoader.Parse(Recipe(", \"seedNodes\": [ \"149.36.0.45:70000\" ]"));
        Assert.Contains(RecipeValidator.Validate(spec), d => d.Code == "networks.main.seedNodes[0]");
    }
}
