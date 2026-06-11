using Forge.Algorithms;
using Forge.Core;
using Xunit;

namespace Forge.Generators.Pos.Tests;

public sealed class QtumPosGeneratorTests : IDisposable
{
    private readonly string _baseTree = Path.Combine(Path.GetTempPath(), "qtum-base-" + Guid.NewGuid().ToString("N"));
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "qtum-out-" + Guid.NewGuid().ToString("N"));

    public QtumPosGeneratorTests()
    {
        // Lay out a minimal Qtum cmake-kernel source tree from the checked-in fixture.
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(Path.Combine(_baseTree, "src", "kernel"));
        File.Copy(
            Path.Combine(fixtures, "qtum-chainparams.cpp"),
            Path.Combine(_baseTree, "src", "kernel", "chainparams.cpp"));
    }

    private static CoinSpec MoonQtumSpec()
    {
        var identity = new CoinIdentity(
            "MoonQtum",
            "MQTM",
            "MoonQtum 11/Jun/2026 a from-scratch Qtum SHA-256d PoW-then-PoS EVM demonstration coin",
            "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f");

        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase)
        {
            // main / testnet keep the base's real (mineable) target; regtest gets the trivial target.
            ["main"] = new NetworkSpec(1749600000, "0x1f00ffff", "4d51544d", 3988, 3989, "mq", 50, 110, 178),
            ["testnet"] = new NetworkSpec(1749600000, "0x1f00ffff", "0d22154d", 13988, 13989, "tmq", 120, 110, 239),
            ["regtest"] = new NetworkSpec(1749600000, "0x207fffff", "fdddc64d", 23988, 23989, "mqrt", 120, 110, 239),
        };

        return new CoinSpec(identity, BaseChain.Qtum, "master", "sha256d", 5_000_000_000L, networks);
    }

    private static GenerationContext Context(string baseTree, string outDir)
        => new(baseTree, outDir, new Sha256dAlgorithm());

    [Fact]
    public void can_generate_only_for_qtum_sha256d()
    {
        var gen = new QtumPosGenerator();
        Assert.Equal(CoinFamily.Pos, gen.Family);
        Assert.Equal(BaseChain.Qtum, gen.Base);
        Assert.True(gen.CanGenerate(MoonQtumSpec()));
        Assert.False(gen.CanGenerate(MoonQtumSpec() with { Base = BaseChain.Kobocoin }));
        Assert.False(gen.CanGenerate(MoonQtumSpec() with { Algorithm = "x15" }));
    }

    [Fact]
    public void patches_identity_and_injects_sha256d_genesis_self_mining_for_all_five_networks()
    {
        GenerationResult result = new QtumPosGenerator().Generate(MoonQtumSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "kernel", "chainparams.cpp"));

        // pszTimestamp + genesis pubkey replaced; originals gone.
        Assert.Contains("MoonQtum 11/Jun/2026 a from-scratch Qtum SHA-256d PoW-then-PoS EVM demonstration coin", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("Sep 02, 2017 Bitcoin breaks $5,000 in latest price frenzy", cp, StringComparison.Ordinal);
        Assert.Contains("04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("040d61d8653448c98731ee5fffd303c15e71ec2057b77f11ab3601979728cdaff2", cp, StringComparison.Ordinal);

        // Mainnet identity ('M' magic, port, base58, bech32, genesis call with reward).
        Assert.Contains("nDefaultPort = 3988;", cp, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[0] = 0x4d;", cp, StringComparison.Ordinal); // 'M'
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,50);", cp, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,178);", cp, StringComparison.Ordinal);
        Assert.Contains("bech32_hrp = \"mq\";", cp, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 0, 0x1f00ffff, 1, 50 * COIN);", cp, StringComparison.Ordinal);

        // Regtest identity + the trivial target applied via the recipe.
        Assert.Contains("nDefaultPort = 23988;", cp, StringComparison.Ordinal);
        Assert.Contains("bech32_hrp = \"mqrt\";", cp, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 0, 0x207fffff, 1, 50 * COIN);", cp, StringComparison.Ordinal);

        // Original Qtum identity gone.
        Assert.DoesNotContain("nDefaultPort = 3888;", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("bech32_hrp = \"qc\";", cp, StringComparison.Ordinal);

        // GENESIS NEUTRALISATION: all 5 hashGenesisBlock asserts -> grind loops; all merkle asserts dropped.
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot", cp, StringComparison.Ordinal);
        Assert.Equal(5, CountOccurrences(cp, "consensus.hashGenesisBlock = genesis.GetHash(); }"));
        Assert.Contains("GENESISMINE", cp, StringComparison.Ordinal);

        // Stale genesis-hash VALUE refs zeroed (main/testnet script_flag_exceptions + BIP34Hash).
        Assert.Contains("uint256{}, SCRIPT_VERIFY_NONE);", cp, StringComparison.Ordinal);
        Assert.Contains("consensus.BIP34Hash = uint256{};", cp, StringComparison.Ordinal);

        // chainwork / assumevalid zeroed.
        Assert.Contains("consensus.nMinimumChainWork = uint256{};", cp, StringComparison.Ordinal);
        Assert.Contains("consensus.defaultAssumeValid = uint256{};", cp, StringComparison.Ordinal);

        // No old-genesis brace hash survives anywhere (mainnet, testnet, regtest hashes + old checkpoints).
        Assert.DoesNotContain("000075aef83cf2853580f8ae8ce6f8c3096cfa21d98334d6e3f95e5582ed986c", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("0000e803ee215c0684ca0d2f9220594d3f828617972aad66feb2ba51f5e14222", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("665ed5b402ac0b44efc37d8926332994363e8a7278b7ee9a58fb972efadae943", cp, StringComparison.Ordinal);

        // <cstdio> injected for fprintf (arith_uint256.h is already in the base).
        Assert.Contains("#include <cstdio>", cp, StringComparison.Ordinal);

        Assert.Empty(result.Genesis);
        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"sha256d\"", mining, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_outDir, "COIN.md")));
    }

    [Fact]
    public void generated_chainparams_is_brace_balanced()
    {
        GenerationResult result = new QtumPosGenerator().Generate(MoonQtumSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "kernel", "chainparams.cpp"));
        Assert.Equal(CountOccurrences(cp, "{"), CountOccurrences(cp, "}"));
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
        {
            count++;
            i += needle.Length;
        }

        return count;
    }

    public void Dispose()
    {
        foreach (string dir in new[] { _baseTree, _outDir })
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
