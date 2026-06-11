using Forge.Algorithms;
using Forge.Core;
using Xunit;

namespace Forge.Generators.Masternode.Tests;

public sealed class RaptoreumMasternodeGeneratorTests : IDisposable
{
    private readonly string _baseTree = Path.Combine(Path.GetTempPath(), "rtm-base-" + Guid.NewGuid().ToString("N"));
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "rtm-out-" + Guid.NewGuid().ToString("N"));

    public RaptoreumMasternodeGeneratorTests()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(Path.Combine(_baseTree, "src"));
        File.Copy(Path.Combine(fixtures, "raptoreum-chainparams.cpp"), Path.Combine(_baseTree, "src", "chainparams.cpp"));
        File.Copy(Path.Combine(fixtures, "raptoreum-Makefile.am"), Path.Combine(_baseTree, "src", "Makefile.am"));
    }

    private static CoinSpec MoonRaptSpec()
    {
        var identity = new CoinIdentity(
            "MoonRapt",
            "MRTM",
            "MoonRapt 11/Jun/2026 a from-scratch GhostRider Smartnode demonstration coin",
            "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f");

        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = new NetworkSpec(1749600000, "0x20001fff", "4d52544e", 10326, 10327, "", 61, 17, 128),
            ["testnet"] = new NetworkSpec(1749600000, "0x20001fff", "4d525454", 10330, 10331, "", 123, 19, 239),
            ["regtest"] = new NetworkSpec(1749600000, "0x207fffff", "4d525452", 19999, 19998, "", 140, 19, 239),
        };

        return new CoinSpec(identity, BaseChain.Raptoreum, "master", "ghostrider", 500_000_000_000L, networks);
    }

    private static GenerationContext Context(string baseTree, string outDir)
        => new(baseTree, outDir, new Sha256dAlgorithm());

    [Fact]
    public void can_generate_only_for_raptoreum_ghostrider()
    {
        var gen = new RaptoreumMasternodeGenerator();
        Assert.Equal(CoinFamily.Masternode, gen.Family);
        Assert.Equal(BaseChain.Raptoreum, gen.Base);
        Assert.True(gen.CanGenerate(MoonRaptSpec()));
        Assert.False(gen.CanGenerate(MoonRaptSpec() with { Base = BaseChain.Dash }));
        Assert.False(gen.CanGenerate(MoonRaptSpec() with { Algorithm = "x11" }));
    }

    [Fact]
    public void rewrites_verify_genesis_pow_to_grind_and_adopt_and_patches_four_networks()
    {
        GenerationResult result = new RaptoreumMasternodeGenerator().Generate(MoonRaptSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // VerifyGenesisPOW grind-and-adopt: the blocking assert is gone; the const_cast adopt + the
        // GENESISMINE marker are in.
        Assert.DoesNotContain("assert(genesis.nNonce == block.nNonce);", cp, StringComparison.Ordinal);
        Assert.Contains("const_cast<CBlock&>(genesis).nNonce = block.nNonce;", cp, StringComparison.Ordinal);
        Assert.Contains("GENESISMINE", cp, StringComparison.Ordinal);

        // Identity: timestamp + genesis output pubkey replaced; originals gone.
        Assert.Contains("MoonRapt 11/Jun/2026 a from-scratch GhostRider Smartnode demonstration coin", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("Raptoreum is name of the game", cp, StringComparison.Ordinal);
        Assert.Contains("04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9", cp, StringComparison.Ordinal);

        // Genesis calls: nonce zeroed (grind from 0), recipe time/bits/reward, version 4 kept. Originals gone.
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 0, 0x20001fff, 4, 500000000000);", cp, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 0, 0x207fffff, 4, 500000000000);", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateGenesisBlock(1614369600, 1130,", cp, StringComparison.Ordinal);

        // Mainnet identity (magic 'MRTN', port, base58 in the (1, N) form).
        Assert.Contains("pchMessageStart[0] = 0x4d;", cp, StringComparison.Ordinal);
        Assert.Contains("nDefaultPort = 10326;", cp, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, 61);", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("nDefaultPort = 10226;", cp, StringComparison.Ordinal);

        // No managed genesis constants (mined on the box).
        Assert.Empty(result.Genesis);
        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"ghostrider\"", mining, StringComparison.Ordinal);
    }

    [Fact]
    public void generated_chainparams_is_brace_balanced()
    {
        GenerationResult result = new RaptoreumMasternodeGenerator().Generate(MoonRaptSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        Assert.Equal(CountOccurrences(cp, "{"), CountOccurrences(cp, "}"));
    }

    [Fact]
    public void rebrands_daemon_cli_tx_triple_leaving_wallet_alone()
    {
        GenerationResult result = new RaptoreumMasternodeGenerator().Generate(MoonRaptSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string mk = File.ReadAllText(Path.Combine(_outDir, "src", "Makefile.am"));

        Assert.Contains("bin_PROGRAMS += moonraptd", mk, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moonrapt-cli", mk, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moonrapt-tx", mk, StringComparison.Ordinal);
        Assert.Contains("moonraptd_SOURCES = raptoreumd.cpp", mk, StringComparison.Ordinal);

        // The -wallet is NOT part of the triple and is left alone (like Dash's -wallet).
        Assert.Contains("bin_PROGRAMS += raptoreum-wallet", mk, StringComparison.Ordinal);
        Assert.Contains("raptoreum_wallet_SOURCES = bitcoin-wallet.cpp", mk, StringComparison.Ordinal);

        Assert.DoesNotContain("\nraptoreumd_SOURCES", mk, StringComparison.Ordinal);
    }

    [Fact]
    public void neutralises_all_genesis_guards_so_the_self_mined_genesis_is_accepted()
    {
        GenerationResult result = new RaptoreumMasternodeGenerator().Generate(MoonRaptSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Every reference to the BASE's genesis that would reject a freshly mined one is gone:
        Assert.DoesNotContain("consensus.hashGenesisBlock ==", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("genesis.hashMerkleRoot ==", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("b79e5df07278b9567ada8fc655ffbfa9d3f586dc38da3dd93053686f41caeea0", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("64c9cc82f05f4326e49fd4b21a48494b02b12a707de67a47c7e8e1102b0f1d9b", cp, StringComparison.Ordinal);
        Assert.Contains("consensus.nMinimumChainWork = uint256S(\"0x00\");", cp, StringComparison.Ordinal);
        Assert.Contains("consensus.defaultAssumeValid = uint256S(\"0x00\");", cp, StringComparison.Ordinal);
        Assert.Contains("checkpointData = (CCheckpointData) { {} };", cp, StringComparison.Ordinal);
        // The adopt rewrite is still in place.
        Assert.Contains("const_cast<CBlock&>(genesis).nNonce = block.nNonce;", cp, StringComparison.Ordinal);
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
