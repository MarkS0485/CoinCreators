using Forge.Algorithms;
using Forge.Core;
using Xunit;

namespace Forge.Generators.Pos.Tests;

public sealed class VeilPosGeneratorTests : IDisposable
{
    private readonly string _baseTree = Path.Combine(Path.GetTempPath(), "veil-base-" + Guid.NewGuid().ToString("N"));
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "veil-out-" + Guid.NewGuid().ToString("N"));

    public VeilPosGeneratorTests()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(Path.Combine(_baseTree, "src"));
        File.Copy(
            Path.Combine(fixtures, "veil-chainparams.cpp"),
            Path.Combine(_baseTree, "src", "chainparams.cpp"));
        File.Copy(
            Path.Combine(fixtures, "veil-Makefile.am"),
            Path.Combine(_baseTree, "src", "Makefile.am"));
    }

    private static CoinSpec MoonVeilSpec()
    {
        var identity = new CoinIdentity(
            "MoonVeil",
            "MVEIL",
            "MoonVeil 11/Jun/2026 a from-scratch RingCT/Zerocoin privacy demonstration coin",
            "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f");

        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = new NetworkSpec(1749600000, "0x1e0ffff0", "564d4e31", 48810, 48812, "mv", 70, 5, 128),
            ["testnet"] = new NetworkSpec(1749600000, "0x1e0ffff0", "564d5431", 48811, 48813, "tmv", 111, 196, 239),
            ["regtest"] = new NetworkSpec(1749600000, "0x207fffff", "564d5231", 48821, 48823, "rmv", 111, 196, 239),
        };

        return new CoinSpec(identity, BaseChain.Veil, "master", "sha256d", 5_000_000_000L, networks);
    }

    private static GenerationContext Context(string baseTree, string outDir)
        => new(baseTree, outDir, new Sha256dAlgorithm());

    [Fact]
    public void can_generate_only_for_veil_sha256d()
    {
        var gen = new VeilPosGenerator();
        Assert.Equal(CoinFamily.Pos, gen.Family);
        Assert.Equal(BaseChain.Veil, gen.Base);
        Assert.True(gen.CanGenerate(MoonVeilSpec()));
        Assert.False(gen.CanGenerate(MoonVeilSpec() with { Base = BaseChain.Pivx }));
        Assert.False(gen.CanGenerate(MoonVeilSpec() with { Algorithm = "x16rt" }));
    }

    [Fact]
    public void patches_identity_and_drops_extended_header_genesis_asserts_for_all_networks()
    {
        GenerationResult result = new VeilPosGenerator().Generate(MoonVeilSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // pszTimestamp replaced; original gone.
        Assert.Contains("MoonVeil 11/Jun/2026 a from-scratch RingCT/Zerocoin privacy demonstration coin", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("NPR 01/Jan/2019 NASA Probe Sends Pictures", cp, StringComparison.Ordinal);

        // Mainnet identity.
        Assert.Contains("nDefaultPort = 48810;", cp, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[0] = 0x56;", cp, StringComparison.Ordinal); // 'V'
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,70);", cp, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,128);", cp, StringComparison.Ordinal);
        Assert.Contains("bech32Prefixes[BASE_ADDRESS].assign(\"mv\", &\"mv\"[2]);", cp, StringComparison.Ordinal);

        // Mainnet genesis call: nonce zeroed (built-in X16RT loop grinds), recipe nTime/nBits/reward.
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 0, 0x1e0ffff0, 1, 5000000000);", cp, StringComparison.Ordinal);
        // Regtest genesis call (its own literal): easy target so the built-in grind is instant.
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 0, 0x207fffff, 1, 5000000000);", cp, StringComparison.Ordinal);
        // Original mainnet/regtest genesis calls gone.
        Assert.DoesNotContain("CreateGenesisBlock(nTimeStart, nNonce, 0x1e0ffff0, 1, 50 * COIN);", cp.Substring(0, IndexOfRegion(cp, "class CDevNetParams")), StringComparison.Ordinal);
        Assert.DoesNotContain("CreateGenesisBlock(1597617372, 3962663, 0x207fffff, 1, 50 * COIN);", cp, StringComparison.Ordinal);

        // ALL extended-header genesis asserts dropped across every network.
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock == uint256S", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot == uint256S", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashWitnessMerkleRoot == uint256S", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashVeilData == uint256S", cp, StringComparison.Ordinal);

        // GENESISMINE provenance print injected once per network class (4: main/testnet/devnet/regtest).
        Assert.Equal(4, CountOccurrences(cp, "GENESISMINE"));
        Assert.Equal(4, CountOccurrences(cp, "consensus.hashGenesisBlock = genesis.GetHash(); fprintf(stderr, \"GENESISMINE"));

        // <cstdio> for the fprintf (Veil includes <chainparams.h> with angle brackets).
        Assert.Contains("#include <cstdio>", cp, StringComparison.Ordinal);

        // Fresh-chain gating cleared: chainwork + assumevalid zeroed; checkpoint maps emptied.
        Assert.DoesNotContain("nMinimumChainWork = uint256S(\"0x000000000000000000000000000000000000000000000000000000005442ac21\")", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("{ 95, uint256S(", cp, StringComparison.Ordinal);

        Assert.Empty(result.Genesis);
        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"sha256d\"", mining, StringComparison.Ordinal);
        Assert.Contains("\"powAlgorithm\": \"x16rt\"", mining, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_outDir, "COIN.md")));
    }

    [Fact]
    public void generated_chainparams_is_brace_balanced()
    {
        GenerationResult result = new VeilPosGenerator().Generate(MoonVeilSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        Assert.Equal(CountOccurrences(cp, "{"), CountOccurrences(cp, "}"));
    }

    [Fact]
    public void rebrands_lowercase_autotools_triple()
    {
        GenerationResult result = new VeilPosGenerator().Generate(MoonVeilSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string mk = File.ReadAllText(Path.Combine(_outDir, "src", "Makefile.am"));

        // bin_PROGRAMS entries rebranded  -  cli + tx share one += line.
        Assert.Contains("bin_PROGRAMS += moonveild", mk, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moonveil-cli moonveil-tx", mk, StringComparison.Ordinal);

        // Per-program variable prefixes rebranded; RHS source filenames left untouched.
        Assert.Contains("moonveild_SOURCES = veild.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moonveil_cli_SOURCES = veil-cli.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moonveil_tx_SOURCES = veil-tx.cpp", mk, StringComparison.Ordinal);

        // No leftover old daemon entry / variable.
        Assert.DoesNotContain("bin_PROGRAMS += veild\n", mk, StringComparison.Ordinal);
        Assert.DoesNotContain("\nveild_SOURCES", mk, StringComparison.Ordinal);
    }

    private static int IndexOfRegion(string haystack, string anchor)
    {
        int i = haystack.IndexOf(anchor, StringComparison.Ordinal);
        return i < 0 ? haystack.Length : i;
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
