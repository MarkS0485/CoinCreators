using System.Linq;
using CoinCreators.Core;
using Xunit;

namespace CoinCreators.Core.Tests;

public class KnobValidationTests
{
    private const string Pub =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    private static string Recipe(string extraBlocks) => $$"""
    {
      "schema": "coincreators-recipe/v1",
      "identity": { "name": "X", "ticker": "X", "pszTimestamp": "x", "genesisPubKeyHex": "{{Pub}}" },
      "base": "Bitcoin", "algorithm": "sha256d", "genesisRewardSatoshis": 5000000000,
      {{extraBlocks}}
      "networks": {
        "main":    { "nTime": 1, "nBits": "0x207fffff", "magicBytes": "00000000", "p2pPort": 1, "rpcPort": 2, "bech32Hrp": "x", "pubkeyAddressPrefix": 0, "scriptAddressPrefix": 5, "secretKeyPrefix": 128 },
        "testnet": { "nTime": 1, "nBits": "0x207fffff", "magicBytes": "00000001", "p2pPort": 3, "rpcPort": 4, "bech32Hrp": "tx", "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239 },
        "regtest": { "nTime": 1, "nBits": "0x207fffff", "magicBytes": "00000002", "p2pPort": 5, "rpcPort": 6, "bech32Hrp": "rx", "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239 }
      }
    }
    """;

    [Fact]
    public void valid_knobs_produce_no_errors()
    {
        CoinSpec spec = RecipeLoader.Parse(Recipe("""
            "economics": { "blockTargetSpacingSeconds": 120, "initialBlockRewardSatoshis": 5000000000 },
            "difficulty": { "noRetargeting": true },
            "checkpointing": { "maxReorgDepth": 100, "static": [ { "height": 0, "hash": "0000000000000000000000000000000000000000000000000000000000000abc" } ] },
            """));

        Assert.Empty(RecipeValidator.Validate(spec));
    }

    [Fact]
    public void non_positive_spacing_is_rejected()
    {
        CoinSpec spec = RecipeLoader.Parse(Recipe("\"economics\": { \"blockTargetSpacingSeconds\": 0 },"));
        Assert.Contains(RecipeValidator.Validate(spec), d => d.Code == "economics.blockTargetSpacingSeconds");
    }

    [Fact]
    public void malformed_checkpoint_hash_is_rejected()
    {
        CoinSpec spec = RecipeLoader.Parse(Recipe("""
            "checkpointing": { "static": [ { "height": 10, "hash": "deadbeef" } ] },
            """));
        Assert.Contains(RecipeValidator.Validate(spec), d => d.Code == "checkpointing.static");
    }
}
