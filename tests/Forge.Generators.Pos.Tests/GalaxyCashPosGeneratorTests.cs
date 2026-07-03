using Forge.Algorithms;
using Forge.Core;
using Xunit;

namespace Forge.Generators.Pos.Tests;

public sealed class GalaxyCashPosGeneratorTests : IDisposable
{
    private readonly string _baseTree = Path.Combine(Path.GetTempPath(), "gx-base-" + Guid.NewGuid().ToString("N"));
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "gx-out-" + Guid.NewGuid().ToString("N"));

    public GalaxyCashPosGeneratorTests()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(Path.Combine(_baseTree, "src"));
        File.Copy(
            Path.Combine(fixtures, "galaxycash-chainparams.cpp"),
            Path.Combine(_baseTree, "src", "chainparams.cpp"));
        File.Copy(
            Path.Combine(fixtures, "galaxycash-Makefile.am"),
            Path.Combine(_baseTree, "src", "Makefile.am"));
    }

    private static CoinSpec MoonGalaxySpec()
    {
        // Single-token name so DeriveBinaryName() yields "moongalaxy" when no explicit branding is set;
        // this test passes branding via the recipe path elsewhere, but here we rely on the derived name.
        var identity = new CoinIdentity(
            "MoonGalaxy",
            "MGLX",
            "MoonGalaxy 11/Jun/2026 a from-scratch GalaxyCash X12 PoS-hybrid demonstration coin",
            "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f");

        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = new NetworkSpec(1749600000, "0x1e0fffff", "4d474c31", 7644, 7645, "mglx", 50, 110, 178),
            ["testnet"] = new NetworkSpec(1749600000, "0x1e0fffff", "4d474c32", 17644, 17645, "tmglx", 111, 196, 239),
            ["regtest"] = new NetworkSpec(1749600000, "0x207fffff", "4d474c33", 27644, 27645, "rmglx", 111, 196, 239),
        };

        return new CoinSpec(identity, BaseChain.GalaxyCash, "master", "x12", 500_000_000_000L, networks);
    }

    private static GenerationContext Context(string baseTree, string outDir)
        => new(baseTree, outDir, new Sha256dAlgorithm());

    [Fact]
    public void can_generate_only_for_galaxycash_x12()
    {
        var gen = new GalaxyCashPosGenerator();
        Assert.Equal(CoinFamily.Pos, gen.Family);
        Assert.Equal(BaseChain.GalaxyCash, gen.Base);
        Assert.True(gen.CanGenerate(MoonGalaxySpec()));
        Assert.False(gen.CanGenerate(MoonGalaxySpec() with { Base = BaseChain.Pivx }));
        Assert.False(gen.CanGenerate(MoonGalaxySpec() with { Algorithm = "x11" }));
    }

    [Fact]
    public void patches_identity_and_injects_x12_genesis_self_mining()
    {
        GenerationResult result = new GalaxyCashPosGenerator().Generate(MoonGalaxySpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // pszTimestamp replaced; original gone. (5-arg helper: no genesis pubkey/reward to patch.)
        Assert.Contains("MoonGalaxy 11/Jun/2026 a from-scratch GalaxyCash X12 PoS-hybrid demonstration coin", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("The development of Galaxy Cash started", cp, StringComparison.Ordinal);

        // Mainnet identity.
        Assert.Contains("nDefaultPort = 7644;", cp, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[0] = 0x4d;", cp, StringComparison.Ordinal); // 'M'
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, 50);", cp, StringComparison.Ordinal);

        // Genesis calls repointed: both times = recipe nTime, nonce 0, recipe nBits, nVersion 9 (-> X12).
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 1749600000, 0, 0x1e0fffff, 9);", cp, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 1749600000, 0, 0x207fffff, 9);", cp, StringComparison.Ordinal);
        // Original GalaxyCash genesis calls gone.
        Assert.DoesNotContain("CreateGenesisBlock(1515086697, 1515086697, 1303736", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateGenesisBlock(1345083810, 1345090000, 122894938", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("nDefaultPort = 7604;", cp, StringComparison.Ordinal);
    }

    [Fact]
    public void neutralises_all_old_chain_references_so_the_daemon_does_not_abort()
    {
        GenerationResult result = new GalaxyCashPosGenerator().Generate(MoonGalaxySpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // The old genesis hash must not survive anywhere the daemon asserts against it.
        Assert.DoesNotContain("00000076b947553b6888ca82875e04a4db21fd904aae46589e1d183b63327468", cp, StringComparison.Ordinal);
        // BIP34Hash cleared; chainwork + assumeValid zeroed (and assumeValid normalised to uint256S).
        Assert.DoesNotContain("consensus.BIP34Hash = uint256S(\"0x000002e5", cp, StringComparison.Ordinal);
        Assert.Contains("consensus.BIP34Hash = uint256();", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("0x0000000000000000000000000000000000000000000000000000000000100001", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("consensus.defaultAssumeValid = uint256(\"0x9a4004b1", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("consensus.defaultAssumeValid = uint256(\"0x7590d46b", cp, StringComparison.Ordinal);

        // GenesisH0: the ONE mainnet hashGenesisBlock assert -> a self-mining loop; the merkle assert dropped.
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot", cp, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(cp, "consensus.hashGenesisBlock = genesis.GetHash(); }"));
        Assert.Contains("GENESISMINE", cp, StringComparison.Ordinal);

        // GenesisH0 auto-adds <cstdio> (angle-bracket include base); <arith_uint256.h> already present.
        Assert.Contains("#include <cstdio>", cp, StringComparison.Ordinal);
        Assert.Contains("#include <arith_uint256.h>", cp, StringComparison.Ordinal);

        Assert.Empty(result.Genesis);
        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"x12\"", mining, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_outDir, "COIN.md")));
    }

    [Fact]
    public void generated_chainparams_is_brace_balanced()
    {
        GenerationResult result = new GalaxyCashPosGenerator().Generate(MoonGalaxySpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        Assert.Equal(CountOccurrences(cp, "{"), CountOccurrences(cp, "}"));
    }

    [Fact]
    public void rebrands_autotools_triple()
    {
        GenerationResult result = new GalaxyCashPosGenerator().Generate(MoonGalaxySpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string mk = File.ReadAllText(Path.Combine(_outDir, "src", "Makefile.am"));

        // bin_PROGRAMS entries rebranded  -  including cli+tx sharing one += line.
        Assert.Contains("bin_PROGRAMS += moongalaxyd", mk, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moongalaxy-cli moongalaxy-tx", mk, StringComparison.Ordinal);

        // Per-program variable prefixes rebranded; RHS source filenames preserved.
        Assert.Contains("moongalaxyd_SOURCES = galaxycashd.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moongalaxy_cli_SOURCES = galaxycash-cli.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moongalaxy_tx_SOURCES = galaxycash-tx.cpp", mk, StringComparison.Ordinal);

        // No leftover base daemon entry / variable.
        Assert.DoesNotContain("bin_PROGRAMS += galaxycashd", mk, StringComparison.Ordinal);
        Assert.DoesNotContain("\ngalaxycashd_SOURCES", mk, StringComparison.Ordinal);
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
