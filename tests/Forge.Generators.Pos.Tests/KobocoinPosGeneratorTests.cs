using Forge.Algorithms;
using Forge.Core;
using Xunit;

namespace Forge.Generators.Pos.Tests;

public sealed class KobocoinPosGeneratorTests : IDisposable
{
    private readonly string _baseTree = Path.Combine(Path.GetTempPath(), "kobo-base-" + Guid.NewGuid().ToString("N"));
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "kobo-out-" + Guid.NewGuid().ToString("N"));

    public KobocoinPosGeneratorTests()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(Path.Combine(_baseTree, "src"));
        File.Copy(
            Path.Combine(fixtures, "kobocoin-chainparams.cpp"),
            Path.Combine(_baseTree, "src", "chainparams.cpp"));
        File.Copy(
            Path.Combine(fixtures, "kobocoin-Makefile.am"),
            Path.Combine(_baseTree, "src", "Makefile.am"));
    }

    private static CoinSpec MoonKoboSpec()
    {
        // Single-token name so DeriveBinaryName() yields "moonkobo" (no explicit branding here).
        var identity = new CoinIdentity(
            "MoonKobo",
            "MKOBO",
            "MoonKobo 11/Jun/2026 a from-scratch X15 PoS-hybrid demonstration coin",
            "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f");

        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = new NetworkSpec(1749600000, "0x1e0fffff", "4b4f4d4e", 9211, 9212, "", 45, 8, 173),
            ["testnet"] = new NetworkSpec(1749600000, "0x1e0fffff", "4b4f4d54", 19211, 19212, "", 111, 196, 239),
            ["regtest"] = new NetworkSpec(1749600000, "0x207fffff", "4b4f4d52", 19311, 19312, "", 111, 196, 239),
        };

        return new CoinSpec(identity, BaseChain.Kobocoin, "master", "x15", 5_000_000_000L, networks);
    }

    private static GenerationContext Context(string baseTree, string outDir)
        => new(baseTree, outDir, new Sha256dAlgorithm());

    [Fact]
    public void can_generate_only_for_kobocoin_x15()
    {
        var gen = new KobocoinPosGenerator();
        Assert.Equal(CoinFamily.Pos, gen.Family);
        Assert.Equal(BaseChain.Kobocoin, gen.Base);
        Assert.True(gen.CanGenerate(MoonKoboSpec()));
        Assert.False(gen.CanGenerate(MoonKoboSpec() with { Base = BaseChain.Pivx }));
        Assert.False(gen.CanGenerate(MoonKoboSpec() with { Algorithm = "x11" }));
    }

    [Fact]
    public void patches_identity_and_injects_x15_genesis_self_mining_for_three_networks()
    {
        GenerationResult result = new KobocoinPosGenerator().Generate(MoonKoboSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // pszTimestamp replaced; original gone. (No genesis pubkey to patch in the 4-arg helper.)
        Assert.Contains("MoonKobo 11/Jun/2026 a from-scratch X15 PoS-hybrid demonstration coin", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("World Leaders Head Paris March", cp, StringComparison.Ordinal);

        // Mainnet identity.
        Assert.Contains("nDefaultPort = 9211;", cp, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[0] = 0x4b;", cp, StringComparison.Ordinal); // 'K'
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,45);", cp, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,173);", cp, StringComparison.Ordinal);

        // Regtest identity + the lowered (trivial) target applied via the 4-arg genesis call.
        Assert.Contains("nDefaultPort = 19311;", cp, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 0, 0x207fffff, 1);", cp, StringComparison.Ordinal);
        // Main/testnet keep the hard target via the recipe.
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 0, 0x1e0fffff, 1);", cp, StringComparison.Ordinal);
        // Original Kobocoin genesis call gone.
        Assert.DoesNotContain("CreateGenesisBlock(1421090888, 219702, 0x1e0fffff, 1);", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("nDefaultPort = 9011;", cp, StringComparison.Ordinal);

        // GenesisH0: all 3 hashGenesisBlock asserts -> self-mining loops; all merkle asserts dropped.
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot", cp, StringComparison.Ordinal);
        Assert.Equal(3, CountOccurrences(cp, "consensus.hashGenesisBlock = genesis.GetHash(); }"));
        Assert.Contains("GENESISMINE", cp, StringComparison.Ordinal);

        // Quote-include base: the generator injects BOTH loop headers itself (GenesisH0 wouldn't).
        Assert.Contains("#include <cstdio>", cp, StringComparison.Ordinal);
        Assert.Contains("#include <arith_uint256.h>", cp, StringComparison.Ordinal);

        Assert.Empty(result.Genesis);
        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"x15\"", mining, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_outDir, "COIN.md")));
    }

    [Fact]
    public void generated_chainparams_is_brace_balanced()
    {
        GenerationResult result = new KobocoinPosGenerator().Generate(MoonKoboSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        Assert.Equal(CountOccurrences(cp, "{"), CountOccurrences(cp, "}"));
    }

    [Fact]
    public void rebrands_capitalised_autotools_triple()
    {
        GenerationResult result = new KobocoinPosGenerator().Generate(MoonKoboSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string mk = File.ReadAllText(Path.Combine(_outDir, "src", "Makefile.am"));

        // bin_PROGRAMS entries rebranded  -  including the two programs sharing one += line.
        Assert.Contains("bin_PROGRAMS += moonkobod", mk, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moonkobo-cli moonkobo-tx", mk, StringComparison.Ordinal);

        // Per-program variable prefixes rebranded.
        Assert.Contains("moonkobod_SOURCES = bitcoind.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moonkobo_cli_SOURCES = bitcoin-cli.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moonkobo_tx_SOURCES = bitcoin-tx.cpp", mk, StringComparison.Ordinal);

        // No leftover capitalised daemon entry / variable.
        Assert.DoesNotContain("bin_PROGRAMS += Kobocoind", mk, StringComparison.Ordinal);
        Assert.DoesNotContain("\nKobocoind_SOURCES", mk, StringComparison.Ordinal);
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
