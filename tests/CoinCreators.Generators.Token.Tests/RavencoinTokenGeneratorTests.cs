using CoinCreators.Algorithms;
using CoinCreators.Core;
using CoinCreators.Generators.Token;
using Xunit;

namespace CoinCreators.Generators.Token.Tests;

/// <summary>
/// Drives <see cref="RavencoinTokenGenerator"/> against a fixture base tree built from the exact
/// patch-anchor lines of Ravencoin v4.6.1's <c>src/chainparams.cpp</c> and <c>src/Makefile.am</c>.
/// The genesis is mined by the daemon on the box (X16R), so the test asserts the daemon-mine loops
/// were injected — not any concrete genesis hash.
/// </summary>
public sealed class RavencoinTokenGeneratorTests : IDisposable
{
    private readonly string _baseTree =
        Path.Combine(Path.GetTempPath(), "cc-token-base-" + Guid.NewGuid().ToString("N"));

    private readonly string _outDir =
        Path.Combine(Path.GetTempPath(), "cc-token-out-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void generates_a_patched_ravencoin_tree_with_daemon_mined_genesis_and_low_asset_activation()
    {
        BuildBaseTree();
        CoinSpec spec = LoadRecipe();

        GenerationResult result = Run(spec);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        // Genesis is daemon-mined: no managed constants returned.
        Assert.Empty(result.Genesis);

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // --- Genesis: every assert replaced by a daemon-mine loop. ---
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock", chainparams, StringComparison.Ordinal);
        Assert.Contains("GENESISMINE", chainparams, StringComparison.Ordinal);
        // One mining loop per network.
        Assert.Equal(3, CountOccurrences(chainparams, "GENESISMINE"));
        // The merkle asserts were neutralised, not left dangling.
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot", chainparams, StringComparison.Ordinal);
        // cstdio was added for fprintf (Ravencoin uses the quote-include form).
        Assert.Contains("#include <cstdio>", chainparams, StringComparison.Ordinal);

        // --- Identity: coinbase message + genesis output pubkey changed (global). ---
        Assert.Contains("MoonToken 08/Jun/2026", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "The Times 03/Jan/2018 Bitcoin is name of the game", chainparams, StringComparison.Ordinal);

        // --- Mainnet network identity. ---
        Assert.Contains("nDefaultPort = 9767;", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[0] = 0x4d;", chainparams, StringComparison.Ordinal); // 'M'
        Assert.Contains("pchMessageStart[3] = 0x41;", chainparams, StringComparison.Ordinal); // 'A'
        Assert.Contains(
            "base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,50);",
            chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,60);",
            chainparams, StringComparison.Ordinal);

        // --- Reward rewritten to satoshi literal on the ACTIVE genesis call only. ---
        Assert.Contains("0x1e00ffff, 4, 500000000000);", chainparams, StringComparison.Ordinal);
        // The commented-out genesis-search scaffold still mentions the original reward, untouched.
        Assert.Contains("0x1e00ffff, 2, 5000 * COIN);", chainparams, StringComparison.Ordinal);

        // --- Asset activation lowered (the defining token feature). ---
        Assert.Contains("nAssetActivationHeight = 10;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("nAssetActivationHeight = 435456;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("nAssetActivationHeight = 6048;", chainparams, StringComparison.Ordinal);
        // Two networks lowered (main + testnet); regtest was already 0.
        Assert.Equal(2, CountOccurrences(chainparams, "nAssetActivationHeight = 10;"));
        Assert.Contains("nAssetActivationHeight = 0;", chainparams, StringComparison.Ordinal);

        // --- No bech32 anchors were invented (Ravencoin has none). ---
        Assert.DoesNotContain("bech32_hrp", chainparams, StringComparison.Ordinal);

        // --- Side artifacts. ---
        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"x16r\"", mining, StringComparison.Ordinal);
        Assert.Contains("\"minedBy\": \"daemon\"", mining, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_outDir, "COIN.md")));
    }

    [Fact]
    public void brands_binary_names_in_makefile_am()
    {
        BuildBaseTree();
        CoinSpec spec = LoadRecipe();

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string makefile = File.ReadAllText(Path.Combine(_outDir, "src", "Makefile.am"));

        // Program names branded to the hyphenated family stem (binaryName => mooncoin-token).
        Assert.Contains("bin_PROGRAMS += mooncoin-tokend", makefile, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += mooncoin-token-cli", makefile, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += mooncoin-token-tx", makefile, StringComparison.Ordinal);

        // Automake canonicalises the program's hyphens to underscores for its per-program variables
        // (mooncoin-tokend => mooncoin_tokend_*); the renamer mirrors that. RHS filenames preserved.
        Assert.Contains("mooncoin_tokend_SOURCES = ravend.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("mooncoin_token_cli_SOURCES = raven-cli.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("mooncoin_token_tx_LDADD = $(LIBRAVEN_COMMON)", makefile, StringComparison.Ordinal);

        // Prefix-based (not suffix-enumerated): an arbitrary automake suffix like _LIBTOOLFLAGS is
        // renamed too, so the rename is COMPLETE for the renamed program.
        Assert.Contains("mooncoin_tokend_LIBTOOLFLAGS = $(AM_LIBTOOLFLAGS)", makefile, StringComparison.Ordinal);

        Assert.DoesNotContain("bin_PROGRAMS += ravend", makefile, StringComparison.Ordinal);
        Assert.DoesNotContain("ravend_SOURCES", makefile, StringComparison.Ordinal);

        // CONSISTENCY: no stray old-prefix automake variable survives for any renamed program.
        Assert.False(HasLineLeadingPrefix(makefile, "ravend_"), $"stray ravend_* variable remains:\n{makefile}");
        Assert.False(HasLineLeadingPrefix(makefile, "raven_cli_"), $"stray raven_cli_* variable remains:\n{makefile}");
        Assert.False(HasLineLeadingPrefix(makefile, "raven_tx_"), $"stray raven_tx_* variable remains:\n{makefile}");

        // raven-wallet is left alone (not part of the daemon/cli/tx triple): its bin_PROGRAMS entry AND
        // its per-program variables keep the original prefix.
        Assert.Contains("bin_PROGRAMS += raven-wallet", makefile, StringComparison.Ordinal);
        Assert.Contains("raven_wallet_SOURCES = raven-wallet.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("raven_wallet_LDADD = $(LIBRAVEN_WALLET)", makefile, StringComparison.Ordinal);
    }

    /// <summary>True if any line begins (after CR/LF trimming) with the given program prefix.</summary>
    private static bool HasLineLeadingPrefix(string makefile, string prefix)
    {
        foreach (string raw in makefile.Split('\n'))
        {
            if (raw.TrimEnd('\r').StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void rewrites_the_genesis_output_pubkey_to_the_recipe_value()
    {
        // The shipped moontoken recipe happens to reuse Ravencoin's base pubkey, which would make a
        // "pubkey changed" assertion vacuous. Override the identity with a DISTINCT pubkey so the
        // rewrite (base hex -> recipe hex, inside ParseHex(...) << OP_CHECKSIG) is observable.
        BuildBaseTree();
        const string DistinctPubKey =
            "04a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f901";
        CoinSpec spec = LoadRecipe();
        spec = spec with { Identity = spec.Identity with { GenesisPubKeyHex = DistinctPubKey } };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Base genesis output pubkey is gone; the recipe value is now the ParseHex argument.
        Assert.DoesNotContain(
            "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f",
            chainparams, StringComparison.Ordinal);
        Assert.Contains($"ParseHex(\"{DistinctPubKey}\") << OP_CHECKSIG", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void rejects_a_non_ravencoin_or_non_x16r_spec()
    {
        var gen = new RavencoinTokenGenerator();
        CoinSpec ravenX16R = LoadRecipe();

        Assert.True(gen.CanGenerate(ravenX16R));
        Assert.False(gen.CanGenerate(ravenX16R with { Algorithm = "sha256d" }));
        Assert.False(gen.CanGenerate(ravenX16R with { Base = BaseChain.Bitcoin }));
        Assert.Equal(CoinFamily.Token, gen.Family);
        Assert.Equal(BaseChain.Ravencoin, gen.Base);
    }

    private GenerationResult Run(CoinSpec spec)
    {
        var gen = new RavencoinTokenGenerator();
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
        File.Copy(Path.Combine(fixtures, "chainparams.cpp"), Path.Combine(srcDir, "chainparams.cpp"));
        File.Copy(Path.Combine(fixtures, "Makefile.am"), Path.Combine(srcDir, "Makefile.am"));
    }

    private static CoinSpec LoadRecipe()
    {
        string repoRoot = FindRepoRoot();
        return RecipeLoader.Load(Path.Combine(repoRoot, "samples", "mvp-moontoken.json"));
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
