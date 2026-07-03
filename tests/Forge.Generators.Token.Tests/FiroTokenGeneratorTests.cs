using Forge.Algorithms;
using Forge.Core;
using Forge.Generators.Token;
using Xunit;

namespace Forge.Generators.Token.Tests;

/// <summary>
/// Drives <see cref="FiroTokenGenerator"/> against a minimal fixture built from the exact patch-anchor
/// shapes of Firo's <c>src/chainparams.cpp</c> (classic Zcoin lineage): an extraNonce-carrying
/// <c>CreateGenesisBlock</c>, the <c>ZC_GENESIS_BLOCK_TIME</c> nTime constant, the
/// <c>uint256S("0x..")</c> assert form in both single-line (mainnet) and two-line-wrapped
/// (testnet/devnet) shapes, four networks, the spaced base58 vector form, and the quirky
/// trailing-space assume-valid / minimum-chain-work values. The genesis is mined by the daemon on the
/// box (SHA-256d, because genesis nTime == ZC_GENESIS_BLOCK_TIME stays below the MTP/FiroPoW epochs),
/// so the test asserts the daemon-mine loops were injected  -  not any concrete genesis hash.
/// </summary>
public sealed class FiroTokenGeneratorTests : IDisposable
{
    private readonly string _baseTree =
        Path.Combine(Path.GetTempPath(), "cc-firo-base-" + Guid.NewGuid().ToString("N"));

    private readonly string _outDir =
        Path.Combine(Path.GetTempPath(), "cc-firo-out-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void generates_a_patched_firo_tree_with_daemon_mined_sha256d_genesis()
    {
        BuildBaseTree();
        CoinSpec spec = LoadRecipe();

        GenerationResult result = Run(spec);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        // Genesis is daemon-mined: no managed constants returned.
        Assert.Empty(result.Genesis);

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // --- Genesis: every assert (single-line AND two-line wrapped) replaced by a mine loop. ---
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot", chainparams, StringComparison.Ordinal);
        // main + testnet + devnet each grind; regtest has no hash assert.
        Assert.Equal(3, CountOccurrences(chainparams, "GENESISMINE"));
        // The grind targets SHA-256d GetHash() (not an exotic hash).
        Assert.Contains("UintToArith256(genesis.GetHash()) > bnT", chainparams, StringComparison.Ordinal);
        // cstdio added for fprintf (Firo uses the quote include form; arith_uint256.h already present).
        Assert.Contains("#include <cstdio>", chainparams, StringComparison.Ordinal);

        // --- No old genesis hashes survive anywhere (asserts or checkpoints). ---
        Assert.DoesNotContain("4381deb85b1b2c9843c222944b616d997516dcbd6a964e1eaf0def0830695233", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("aa22adcc12becaf436027ffe62a8fb21b234c58c23865291e5dc52cf53f64fca", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("c4c408cfedb0a03a259d4b3046425a0ac9582f4a33960d6a34d1555538621961", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("f11046292ff76af48b66de6f1a210c09825d2ab4f56975ec507766ebf9c9f443", chainparams, StringComparison.Ordinal);

        // --- Genesis nTime is LEFT at the constant (recipe nTime is NOT substituted in). ---
        Assert.Equal(4, CountOccurrences(chainparams, "CreateGenesisBlock(ZC_GENESIS_BLOCK_TIME,"));

        // --- Identity: coinbase message changed (global); old one gone. ---
        Assert.Contains("MoonFiro a from-scratch Firo", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("Maine Judge Says Nurse", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void rewrites_mainnet_network_identity()
    {
        BuildBaseTree();
        GenerationResult result = Run(LoadRecipe());
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // magicBytes "4d460001" -> bytes 4d 46 00 01; port 28168; base58 50/7/210 (recipe main).
        Assert.Contains("pchMessageStart[0] = 0x4d;", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[1] = 0x46;", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[2] = 0x00;", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[3] = 0x01;", chainparams, StringComparison.Ordinal);
        Assert.Contains("nDefaultPort = 28168;", chainparams, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector < unsigned char > (1, 50);", chainparams, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[SCRIPT_ADDRESS] = std::vector < unsigned char > (1, 7);", chainparams, StringComparison.Ordinal);
        Assert.Contains("base58Prefixes[SECRET_KEY] = std::vector < unsigned char > (1, 210);", chainparams, StringComparison.Ordinal);
        // Old mainnet magic/port gone.
        Assert.DoesNotContain("pchMessageStart[0] = 0xe3;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("nDefaultPort = 8168;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void zeros_assume_valid_and_min_chain_work_and_clears_main_checkpoint()
    {
        BuildBaseTree();
        GenerationResult result = Run(LoadRecipe());
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // All live-network assume-valid hashes zeroed (main/testnet/devnet) + regtest already 0x00 = 4.
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.defaultAssumeValid = uint256S(\"0x00\");"));
        // Min-chain-work zeroed on main/testnet/devnet (3) + regtest already 0x00 = 4.
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.nMinimumChainWork = uint256S(\"0x00\");"));
        // The quirky trailing-space values are gone.
        Assert.DoesNotContain("619cdda4 \"", chainparams, StringComparison.Ordinal);
        // Mainnet height-0 checkpoint pinning the old genesis is cleared to the empty sentinel.
        Assert.Contains("(0, uint256S(\"0x\"))", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void rewrites_genesis_reward_on_named_networks()
    {
        BuildBaseTree();
        GenerationResult result = Run(LoadRecipe());
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // main + testnet + regtest are named regions -> reward 0 * COIN rewritten to the satoshi literal.
        Assert.Equal(3, CountOccurrences(chainparams, ", 5000000000, extraNonce);"));
        // devnet is not a recipe region -> its 0 * COIN reward is left intact.
        Assert.Contains("0x1e0ffff0, 2, 0 * COIN, extraNonce);", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void rejects_a_non_firo_or_non_sha256d_spec()
    {
        var gen = new FiroTokenGenerator();
        CoinSpec firo = LoadRecipe();

        Assert.True(gen.CanGenerate(firo));
        Assert.False(gen.CanGenerate(firo with { Algorithm = "firopow" }));
        Assert.False(gen.CanGenerate(firo with { Base = BaseChain.Bitcoin }));
        Assert.Equal(CoinFamily.Token, gen.Family);
        Assert.Equal(BaseChain.Firo, gen.Base);
    }

    [Fact]
    public void writes_side_artifacts()
    {
        BuildBaseTree();
        GenerationResult result = Run(LoadRecipe());
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"sha256d\"", mining, StringComparison.Ordinal);
        Assert.Contains("\"minedBy\": \"daemon\"", mining, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_outDir, "COIN.md")));
    }

    private GenerationResult Run(CoinSpec spec)
    {
        var gen = new FiroTokenGenerator();
        // The Token generator never invokes the hash algorithm (genesis is daemon-mined), so any
        // IHashAlgorithm is a valid placeholder for the context.
        var context = new GenerationContext(_baseTree, _outDir, new Sha256dAlgorithm());
        return gen.Generate(spec, context);
    }

    private void BuildBaseTree()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        string srcDir = Path.Combine(_baseTree, "src");
        Directory.CreateDirectory(srcDir);
        File.Copy(Path.Combine(fixtures, "firo-chainparams.cpp"), Path.Combine(srcDir, "chainparams.cpp"));
    }

    private static CoinSpec LoadRecipe()
    {
        string repoRoot = FindRepoRoot();
        return RecipeLoader.Load(Path.Combine(repoRoot, "samples", "mvp-firo.json"));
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

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CoinCreators.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("could not locate repo root (CoinCreators.slnx)");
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
