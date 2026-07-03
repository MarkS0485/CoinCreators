using Forge.Algorithms;
using Forge.Core;
using Xunit;

namespace Forge.Generators.Token.Tests;

public sealed class NeoxaTokenGeneratorTests : IDisposable
{
    private readonly string _baseTree = Path.Combine(Path.GetTempPath(), "neoxa-base-" + Guid.NewGuid().ToString("N"));
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "neoxa-out-" + Guid.NewGuid().ToString("N"));

    public NeoxaTokenGeneratorTests()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        string srcDir = Path.Combine(_baseTree, "src");
        Directory.CreateDirectory(srcDir);
        File.Copy(Path.Combine(fixtures, "neoxa-chainparams.cpp"), Path.Combine(srcDir, "chainparams.cpp"));
        File.Copy(Path.Combine(fixtures, "neoxa-Makefile.am"), Path.Combine(srcDir, "Makefile.am"));
    }

    private static CoinSpec MoonNeoSpec()
    {
        var identity = new CoinIdentity(
            "MoonNeo",
            "MNEO",
            "MoonNeo 11/Jun/2026 a from-scratch KawPoW asset-layer demonstration coin",
            "04aaaabbbbccccddddeeeeffff00001111222233334444555566667777888899990000aaaabbbbccccddddeeeeffff0000111122223333444455556666777788");

        // All times below the 1651444217 KawPoW cutoff so the genesis hashes X16R.
        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = new NetworkSpec(1651000000, "0x1e00ffff", "4d4e454f", 8988, 8989, "", 50, 122, 112),
            ["testnet"] = new NetworkSpec(1651000000, "0x20001fff", "4d4e4554", 18988, 18989, "", 42, 124, 114),
            ["regtest"] = new NetworkSpec(1651000000, "0x207fffff", "4d4e4552", 18888, 18889, "", 140, 19, 239),
        };

        return new CoinSpec(identity, BaseChain.Neoxa, "master", "kawpow", 500_000_000_000L, networks);
    }

    private static GenerationContext Context(string baseTree, string outDir)
        => new(baseTree, outDir, new Sha256dAlgorithm());

    [Fact]
    public void can_generate_only_for_neoxa_kawpow()
    {
        var gen = new NeoxaTokenGenerator();
        Assert.Equal(CoinFamily.Token, gen.Family);
        Assert.Equal(BaseChain.Neoxa, gen.Base);
        Assert.True(gen.CanGenerate(MoonNeoSpec()));
        Assert.False(gen.CanGenerate(MoonNeoSpec() with { Base = BaseChain.Ravencoin }));
        Assert.False(gen.CanGenerate(MoonNeoSpec() with { Algorithm = "x16r" }));
    }

    [Fact]
    public void patches_four_networks_and_injects_x16r_genesis_self_mining()
    {
        GenerationResult result = new NeoxaTokenGenerator().Generate(MoonNeoSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Identity.
        Assert.Contains("MoonNeo 11/Jun/2026 a from-scratch KawPoW asset-layer demonstration coin", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("The Times 03/30/2021", cp, StringComparison.Ordinal);

        // Var-time networks: nGenesisTime assignment patched + call nonce zeroed / bits / reward applied.
        Assert.Contains("uint32_t nGenesisTime = 1651000000;", cp, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(nGenesisTime, 0, 0x1e00ffff, 4, 500000000000);", cp, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(nGenesisTime, 0, 0x20001fff, 4, 500000000000);", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("uint32_t nGenesisTime = 1651442858;", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("uint32_t nGenesisTime = 1685977420;", cp, StringComparison.Ordinal);

        // Literal-time networks: devnet keeps version 1, regtest version 4; both get recipe time/bits/reward.
        Assert.Contains("genesis = CreateGenesisBlock(1651000000, 0, 0x207fffff, 1, 500000000000);", cp, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(1651000000, 0, 0x207fffff, 4, 500000000000);", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateGenesisBlock(1417713337", cp, StringComparison.Ordinal);

        // Mainnet identity.
        Assert.Contains("pchMessageStart[0] = 0x4d;", cp, StringComparison.Ordinal);
        Assert.Contains("nDefaultPort = 8988;", cp, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,50);", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("nDefaultPort = 8788;", cp, StringComparison.Ordinal);

        // GenesisH0: all FOUR networks -> self-mining loops; all asserts (incl normalised main/testnet) gone.
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot", cp, StringComparison.Ordinal);
        Assert.Equal(4, CountOccurrences(cp, "consensus.hashGenesisBlock = genesis.GetHash(); }"));

        // cstdio injected; arith_uint256.h was already present (not duplicated).
        Assert.Contains("#include <cstdio>", cp, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(cp, "#include \"arith_uint256.h\""));

        Assert.Empty(result.Genesis);
    }

    [Fact]
    public void generated_chainparams_is_brace_balanced()
    {
        GenerationResult result = new NeoxaTokenGenerator().Generate(MoonNeoSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        Assert.Equal(CountOccurrences(cp, "{"), CountOccurrences(cp, "}"));
    }

    [Fact]
    public void rebrands_daemon_and_cli_skipping_commented_out_tx_entry()
    {
        GenerationResult result = new NeoxaTokenGenerator().Generate(MoonNeoSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string mk = File.ReadAllText(Path.Combine(_outDir, "src", "Makefile.am"));

        // Daemon + cli entries rebranded; the commented-out tx entry is skipped (no throw).
        Assert.Contains("bin_PROGRAMS += moonneod", mk, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moonneo-cli #neoxa-tx", mk, StringComparison.Ordinal);

        // Per-program variables rebranded  -  INCLUDING neoxa_tx_* even though its entry is commented out.
        Assert.Contains("moonneod_SOURCES = neoxad.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moonneo_cli_SOURCES = bitcoin-cli.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moonneo_tx_SOURCES = bitcoin-tx.cpp", mk, StringComparison.Ordinal);
        Assert.DoesNotContain("\nneoxad_SOURCES", mk, StringComparison.Ordinal);
        Assert.DoesNotContain("\nneoxa_tx_SOURCES", mk, StringComparison.Ordinal);
    }

    [Fact]
    public void fails_loud_when_a_genesis_time_is_at_or_above_the_kawpow_cutoff()
    {
        CoinSpec baseSpec = MoonNeoSpec();
        var nets = new Dictionary<string, NetworkSpec>(baseSpec.Networks, StringComparer.OrdinalIgnoreCase)
        {
            // 1651444217 is the cutoff; >= it would hash with KawPoW (unminable by the nonce grind).
            ["testnet"] = baseSpec.Networks["testnet"] with { NTime = 1651444217 },
        };
        CoinSpec spec = baseSpec with { Networks = nets };

        GenerationResult result = new NeoxaTokenGenerator().Generate(spec, Context(_baseTree, _outDir));
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == "genesis");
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
