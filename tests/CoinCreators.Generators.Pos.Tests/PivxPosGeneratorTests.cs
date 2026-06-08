using CoinCreators.Algorithms;
using CoinCreators.Core;
using CoinCreators.Generators.Pos;
using Xunit;

namespace CoinCreators.Generators.Pos.Tests;

public sealed class PivxPosGeneratorTests : IDisposable
{
    private readonly string _baseTree = Path.Combine(Path.GetTempPath(), "ccpos-base-" + Guid.NewGuid().ToString("N"));
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "ccpos-out-" + Guid.NewGuid().ToString("N"));

    public PivxPosGeneratorTests()
    {
        // Lay out a minimal PIVX source tree from the checked-in fixtures.
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(Path.Combine(_baseTree, "src"));
        File.Copy(
            Path.Combine(fixtures, "chainparams.cpp"),
            Path.Combine(_baseTree, "src", "chainparams.cpp"));
        File.Copy(
            Path.Combine(fixtures, "Makefile.am"),
            Path.Combine(_baseTree, "src", "Makefile.am"));
    }

    private static CoinSpec MoonStakeSpec()
    {
        var identity = new CoinIdentity(
            "MoonStake",
            "MOONS",
            "MoonStake 08/Jun/2026 a from-scratch Proof-of-Stake demonstration coin",
            "04a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f901");

        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = new NetworkSpec(1733904000, "0x1e0ffff0", "4d53544d", 41472, 41471, "ms", 51, 16, 213),
            ["testnet"] = new NetworkSpec(1733904000, "0x1e0ffff0", "4d535454", 41474, 41473, "mstestsapling", 140, 20, 239),
            ["regtest"] = new NetworkSpec(1733904000, "0x207fffff", "4d535452", 41476, 41475, "mstestsapling", 140, 20, 239),
        };

        return new CoinSpec(identity, BaseChain.Pivx, "v5.6.1", "quark", 25_000_000_000L, networks);
    }

    private static GenerationContext Context(string baseTree, string outDir)
        => new(baseTree, outDir, new Sha256dAlgorithm());

    [Fact]
    public void can_generate_only_for_pivx_base()
    {
        var gen = new PivxPosGenerator();
        Assert.Equal(CoinFamily.Pos, gen.Family);
        Assert.Equal(BaseChain.Pivx, gen.Base);
        Assert.True(gen.CanGenerate(MoonStakeSpec()));

        var btc = MoonStakeSpec() with { Base = BaseChain.Bitcoin };
        Assert.False(gen.CanGenerate(btc));
    }

    [Fact]
    public void patches_identity_pos_and_injects_genesis_self_mining()
    {
        CoinSpec spec = MoonStakeSpec();
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // pszTimestamp changed, original gone.
        Assert.Contains("MoonStake 08/Jun/2026 a from-scratch Proof-of-Stake demonstration coin", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("U.S. News & World Report Jan 28 2016", chainparams, StringComparison.Ordinal);

        // Genesis output pubkey hex replaced.
        Assert.Contains("ParseHex(\"04a1b2c3d4e5f6", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("04c10e83b2703ccf322f7dbd62dd5855", chainparams, StringComparison.Ordinal);

        // Identity per network (mainnet samples).
        Assert.Contains("nDefaultPort = 41472;", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[0] = 0x4d;", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[3] = 0x4d;", chainparams, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, 51);", chainparams, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, 16);", chainparams, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, 213);", chainparams, StringComparison.Ordinal);
        Assert.Contains("bech32HRPs[SAPLING_PAYMENT_ADDRESS] = \"ms\";", chainparams, StringComparison.Ordinal);

        // Genesis reward + nonce-slot-zeroed call applied per network.
        Assert.Contains("genesis = CreateGenesisBlock(1733904000, 0, 0x1e0ffff0, 1, 25000000000);", chainparams, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(1733904000, 0, 0x207fffff, 1, 25000000000);", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("250 * COIN", chainparams, StringComparison.Ordinal);

        // PoS pulled to 201 on mainnet (the 259201 anchor is gone).
        Assert.Contains("consensus.vUpgrades[Consensus::UPGRADE_POS].nActivationHeight           = 201;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("259201", chainparams, StringComparison.Ordinal);

        // GenesisH0: every hashGenesisBlock assert replaced by the self-mining loop; printf present.
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock", chainparams, StringComparison.Ordinal);
        Assert.Contains("GENESISMINE", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot", chainparams, StringComparison.Ordinal);

        // cstdio ensured for fprintf (PIVX uses the quoted include form).
        Assert.Contains("#include <cstdio>", chainparams, StringComparison.Ordinal);

        // No managed genesis constants — mined on the box.
        Assert.Empty(result.Genesis);

        // genesis-mining.json emitted with the quark algorithm + per-network inputs.
        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"quark\"", mining, StringComparison.Ordinal);
        Assert.Contains("\"nBits\": \"0x1e0ffff0\"", mining, StringComparison.Ordinal);

        // COIN.md summary emitted.
        Assert.True(File.Exists(Path.Combine(_outDir, "COIN.md")));
    }

    [Fact]
    public void rebrands_autotools_program_names()
    {
        CoinSpec spec = MoonStakeSpec();
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string makefile = File.ReadAllText(Path.Combine(_outDir, "src", "Makefile.am"));

        // bin_PROGRAMS entries rebranded.
        Assert.Contains("bin_PROGRAMS += moonstaked", makefile, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moonstake-cli moonstake-tx", makefile, StringComparison.Ordinal);

        // Per-program variable prefixes rebranded.
        Assert.Contains("moonstaked_SOURCES = pivxd.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("moonstaked_LDADD = \\", makefile, StringComparison.Ordinal);
        Assert.Contains("moonstaked_LDADD += $(BOOST_LIBS)", makefile, StringComparison.Ordinal);
        Assert.Contains("moonstake_cli_SOURCES = pivx-cli.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("moonstake_tx_SOURCES = pivx-tx.cpp", makefile, StringComparison.Ordinal);

        // Old program identifiers are gone.
        Assert.DoesNotContain("pivxd_SOURCES", makefile, StringComparison.Ordinal);
        Assert.DoesNotContain("pivx_cli_SOURCES", makefile, StringComparison.Ordinal);
        Assert.DoesNotContain("bin_PROGRAMS += pivxd", makefile, StringComparison.Ordinal);

        // Source filenames (.cpp/.rc) are intentionally left unchanged.
        Assert.Contains("pivxd.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("pivxd-res.rc", makefile, StringComparison.Ordinal);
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
