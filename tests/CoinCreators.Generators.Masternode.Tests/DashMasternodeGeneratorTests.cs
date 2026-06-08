using CoinCreators.Algorithms;
using CoinCreators.Core;
using Xunit;

namespace CoinCreators.Generators.Masternode.Tests;

public sealed class DashMasternodeGeneratorTests : IDisposable
{
    private readonly string _baseTree = Path.Combine(Path.GetTempPath(), "ccmn-base-" + Guid.NewGuid().ToString("N"));
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "ccmn-out-" + Guid.NewGuid().ToString("N"));

    public DashMasternodeGeneratorTests()
    {
        // Lay out a minimal Dash source tree from the checked-in fixtures.
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(Path.Combine(_baseTree, "src"));
        File.Copy(
            Path.Combine(fixtures, "chainparams.cpp"),
            Path.Combine(_baseTree, "src", "chainparams.cpp"));
        File.Copy(
            Path.Combine(fixtures, "Makefile.am"),
            Path.Combine(_baseTree, "src", "Makefile.am"));
    }

    private static CoinSpec MoonDashSpec()
    {
        var identity = new CoinIdentity(
            "MoonDash",
            "MOOND",
            "MoonDash 08/Jun/2026 a from-scratch Masternode demonstration coin",
            "04a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f901");

        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = new NetworkSpec(1733904000, "0x1e0ffff0", "4d444d4e", 29999, 29998, "", 76, 16, 204),
            ["testnet"] = new NetworkSpec(1733904000, "0x1e0ffff0", "4d444d54", 39999, 39998, "", 140, 19, 239),
            ["regtest"] = new NetworkSpec(1733904000, "0x207fffff", "4d444d52", 39899, 39898, "", 140, 19, 239),
        };

        return new CoinSpec(identity, BaseChain.Dash, "v23.1.3", "x11", 5_000_000_000L, networks);
    }

    private static GenerationContext Context(string baseTree, string outDir)
        => new(baseTree, outDir, new Sha256dAlgorithm());

    [Fact]
    public void can_generate_only_for_dash_base()
    {
        var gen = new DashMasternodeGenerator();
        Assert.Equal(CoinFamily.Masternode, gen.Family);
        Assert.Equal(BaseChain.Dash, gen.Base);
        Assert.True(gen.CanGenerate(MoonDashSpec()));

        var btc = MoonDashSpec() with { Base = BaseChain.Bitcoin };
        Assert.False(gen.CanGenerate(btc));
    }

    [Fact]
    public void patches_identity_masternode_and_injects_genesis_self_mining_for_all_four_networks()
    {
        CoinSpec spec = MoonDashSpec();
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // pszTimestamp changed, original gone.
        Assert.Contains("MoonDash 08/Jun/2026 a from-scratch Masternode demonstration coin", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("Wired 09/Jan/2014 The Grand Experiment", chainparams, StringComparison.Ordinal);

        // Genesis output pubkey hex replaced with the recipe value (still inside the
        // ParseHex(...) << OP_CHECKSIG construct); the full base Dash pubkey is gone.
        Assert.Contains(
            "ParseHex(\"04a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f901\") << OP_CHECKSIG",
            chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9",
            chainparams, StringComparison.Ordinal);

        // --- Mainnet identity ---
        Assert.Contains("nDefaultPort = 29999;", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[0] = 0x4d;", chainparams, StringComparison.Ordinal); // 'M'
        Assert.Contains("pchMessageStart[3] = 0x4e;", chainparams, StringComparison.Ordinal); // 'N'
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,76);", chainparams, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,204);", chainparams, StringComparison.Ordinal);

        // --- Testnet identity ---
        Assert.Contains("nDefaultPort = 39999;", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[3] = 0x54;", chainparams, StringComparison.Ordinal); // 'T'

        // --- Devnet identity (reuses testnet ports/prefixes, distinct magic) ---
        // Devnet's nDefaultPort 19799 is gone; it now carries the testnet p2p port like the others
        // (the recipe has no devnet entry, so testnet values are reused).
        Assert.DoesNotContain("nDefaultPort = 19799;", chainparams, StringComparison.Ordinal);

        // --- Regtest identity ---
        Assert.Contains("nDefaultPort = 39899;", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[3] = 0x52;", chainparams, StringComparison.Ordinal); // 'R'

        // All original Dash ports are gone.
        Assert.DoesNotContain("nDefaultPort = 9999;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("nDefaultPort = 19999;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("nDefaultPort = 19899;", chainparams, StringComparison.Ordinal);

        // Genesis reward + nonce-slot-zeroed call applied per network; original `50 * COIN` gone.
        Assert.Contains("genesis = CreateGenesisBlock(1733904000, 0, 0x1e0ffff0, 1, 5000000000);", chainparams, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(1733904000, 0, 0x207fffff, 1, 5000000000);", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("50 * COIN", chainparams, StringComparison.Ordinal);

        // Masternode payments pulled to 240 on main/testnet/devnet; regtest already shipped 240.
        Assert.DoesNotContain("nMasternodePaymentsStartBlock = 100000;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("nMasternodePaymentsStartBlock = 4010;", chainparams, StringComparison.Ordinal);
        Assert.Contains("consensus.nMasternodePaymentsStartBlock = 240;", chainparams, StringComparison.Ordinal);

        // GenesisH0: EVERY hashGenesisBlock assert (all four networks) replaced by the self-mining
        // loop; no original assert remains; printf marker + merkle asserts dropped.
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock", chainparams, StringComparison.Ordinal);
        Assert.Contains("GENESISMINE", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot", chainparams, StringComparison.Ordinal);
        // Four networks => four mining loops injected.
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.hashGenesisBlock = genesis.GetHash(); }"));

        // cstdio ensured for fprintf (Dash uses the angle-bracket include form -> auto-added).
        Assert.Contains("#include <cstdio>", chainparams, StringComparison.Ordinal);

        // No managed genesis constants — mined on the box.
        Assert.Empty(result.Genesis);

        // genesis-mining.json emitted with the x11 algorithm + per-network inputs.
        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"x11\"", mining, StringComparison.Ordinal);
        Assert.Contains("\"nBits\": \"0x1e0ffff0\"", mining, StringComparison.Ordinal);

        // COIN.md summary emitted.
        Assert.True(File.Exists(Path.Combine(_outDir, "COIN.md")));
    }

    [Fact]
    public void rebrands_autotools_program_names()
    {
        CoinSpec spec = MoonDashSpec();
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string makefile = File.ReadAllText(Path.Combine(_outDir, "src", "Makefile.am"));

        // bin_PROGRAMS entries rebranded (each on its own line in Dash).
        Assert.Contains("bin_PROGRAMS += moondashd", makefile, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moondash-cli", makefile, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moondash-tx", makefile, StringComparison.Ordinal);

        // Per-program variable prefixes rebranded.
        Assert.Contains("moondashd_SOURCES = $(bitcoin_daemon_sources) init/bitcoind.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("moondashd_LDADD += $(BOOST_LIBS)", makefile, StringComparison.Ordinal);
        Assert.Contains("moondash_cli_SOURCES = bitcoin-cli.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("moondash_tx_SOURCES = bitcoin-tx.cpp", makefile, StringComparison.Ordinal);

        // Prefix-based (not suffix-enumerated): an arbitrary automake suffix like _LIBTOOLFLAGS is
        // renamed too, so the rename is COMPLETE for the renamed program.
        Assert.Contains("moondashd_LIBTOOLFLAGS = $(AM_LIBTOOLFLAGS)", makefile, StringComparison.Ordinal);

        // Old program identifiers are gone (line-leading, so "moondashd_SOURCES" is not a false hit).
        Assert.DoesNotContain("\ndashd_SOURCES", makefile, StringComparison.Ordinal);
        Assert.DoesNotContain("\ndash_cli_SOURCES", makefile, StringComparison.Ordinal);
        Assert.DoesNotContain("bin_PROGRAMS += dashd\n", makefile, StringComparison.Ordinal);
        Assert.DoesNotContain("bin_PROGRAMS += dash-cli\n", makefile, StringComparison.Ordinal);

        // CONSISTENCY: no stray old-prefix automake variable survives for any renamed program.
        Assert.False(HasLineLeadingPrefix(makefile, "dashd_"), $"stray dashd_* variable remains:\n{makefile}");
        Assert.False(HasLineLeadingPrefix(makefile, "dash_cli_"), $"stray dash_cli_* variable remains:\n{makefile}");
        Assert.False(HasLineLeadingPrefix(makefile, "dash_tx_"), $"stray dash_tx_* variable remains:\n{makefile}");

        // Source filenames (.cpp/.rc) are intentionally left unchanged.
        Assert.Contains("dashd-res.rc", makefile, StringComparison.Ordinal);
        Assert.Contains("dash-cli-res.rc", makefile, StringComparison.Ordinal);

        // dash-node / dash-wallet are left alone (not part of the daemon/cli/tx triple): their
        // bin_PROGRAMS entries AND their per-program variables keep the original prefix.
        Assert.Contains("bin_PROGRAMS += dash-node", makefile, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += dash-wallet", makefile, StringComparison.Ordinal);
        Assert.Contains("dash_node_SOURCES = $(bitcoin_daemon_sources) init/bitcoin-node.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("dash_node_LDADD = $(LIBBITCOIN_NODE) $(bitcoin_bin_ldadd)", makefile, StringComparison.Ordinal);
        Assert.Contains("dash_wallet_SOURCES = bitcoin-wallet.cpp", makefile, StringComparison.Ordinal);
    }

    /// <summary>True if any line begins (after CR/LF trimming) with <paramref name="prefix"/> - a
    /// surviving line-leading automake variable with that program prefix.</summary>
    private static bool HasLineLeadingPrefix(string makefile, string prefix)
    {
        foreach (string raw in makefile.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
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
