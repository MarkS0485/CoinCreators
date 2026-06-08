using CoinCreators.Core;
using Xunit;

namespace CoinCreators.Core.Tests;

public sealed class RecipeTests
{
    private const string ValidRecipe = """
        {
          "schema": "coincreators-recipe/v1",
          "identity": {
            "name": "MoonCoin", "ticker": "MOON",
            "pszTimestamp": "MoonCoin demo",
            "genesisPubKeyHex": "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f"
          },
          "base": "Bitcoin", "baseVersion": "v29.1", "algorithm": "sha256d",
          "genesisRewardSatoshis": 5000000000,
          "networks": {
            "main":    { "nTime": 1733904000, "nBits": "0x1e0ffff0", "magicBytes": "4d4f4e41", "p2pPort": 9333,  "rpcPort": 9332,  "bech32Hrp": "moon",  "pubkeyAddressPrefix": 50,  "scriptAddressPrefix": 5,   "secretKeyPrefix": 178 },
            "testnet": { "nTime": 1733904000, "nBits": "0x1e0ffff0", "magicBytes": "4d4f4e54", "p2pPort": 19333, "rpcPort": 19332, "bech32Hrp": "tmoon", "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239 },
            "regtest": { "nTime": 1733904000, "nBits": "0x207fffff", "magicBytes": "4d4f4e52", "p2pPort": 19444, "rpcPort": 19443, "bech32Hrp": "rmoon", "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239 }
          }
        }
        """;

    [Fact]
    public void loads_and_validates_a_well_formed_recipe()
    {
        CoinSpec spec = RecipeLoader.Parse(ValidRecipe);

        Assert.Equal("MoonCoin", spec.Identity.Name);
        Assert.Equal(BaseChain.Bitcoin, spec.Base);
        Assert.Equal(3, spec.Networks.Count);
        Assert.Equal(0x1e0ffff0u, spec.Networks["main"].ParseNBits());
        Assert.Equal(new byte[] { 0x4d, 0x4f, 0x4e, 0x41 }, spec.Networks["main"].ParseMagicBytes());
        Assert.Empty(RecipeValidator.Validate(spec));
    }

    [Fact]
    public void rejects_bad_magic_bad_port_and_bad_pubkey()
    {
        CoinSpec spec = RecipeLoader.Parse(ValidRecipe) with
        {
            Identity = new CoinIdentity("X", "X", "msg", "deadbeef"), // too short / not 04
        };
        var broken = spec.Networks.ToDictionary(kv => kv.Key, kv => kv.Value);
        broken["main"] = broken["main"] with { MagicBytes = "zz", P2pPort = 0 };
        spec = spec with { Networks = broken };

        IReadOnlyList<Diagnostic> issues = RecipeValidator.Validate(spec);

        Assert.Contains(issues, d => d.Code == "identity.genesisPubKeyHex");
        Assert.Contains(issues, d => d.Code == "networks.main.magicBytes");
        Assert.Contains(issues, d => d.Code == "networks.main.p2pPort");
    }

    [Fact]
    public void rejects_a_missing_network()
    {
        CoinSpec spec = RecipeLoader.Parse(ValidRecipe);
        var only = spec.Networks.Where(kv => kv.Key != "regtest").ToDictionary(kv => kv.Key, kv => kv.Value);
        spec = spec with { Networks = only };

        Assert.Contains(RecipeValidator.Validate(spec), d => d.Code == "networks" && d.Message.Contains("regtest", StringComparison.Ordinal));
    }
}
