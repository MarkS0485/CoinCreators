using CoinCreators.Algorithms;
using CoinCreators.Core;
using CoinCreators.Generators.Token;
using Xunit;

namespace CoinCreators.Generators.Token.Tests;

/// <summary>
/// Drives <see cref="RavencoinTokenGenerator"/> against a fixture base tree built from the exact
/// patch-anchor lines of Ravencoin v4.6.1's <c>src/chainparams.cpp</c>, <c>src/validation.cpp</c>
/// and <c>src/Makefile.am</c>. The genesis is mined by the daemon on the box (X16R), so the test
/// asserts the daemon-mine loops were injected — not any concrete genesis hash.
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

    // -------------------------------------------------------------------------
    // Economics knob: blockTargetSpacingSeconds
    // -------------------------------------------------------------------------

    [Fact]
    public void economics_blockTargetSpacing_patches_nPowTargetSpacing_per_network()
    {
        BuildBaseTree();
        CoinSpec spec = LoadRecipe() with
        {
            Economics = new EconomicsSpec(BlockTargetSpacingSeconds: 60)
        };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // All three network regions have the spacing overridden.
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.nPowTargetSpacing = 60;"));
        // The original compound expression is gone.
        Assert.DoesNotContain("consensus.nPowTargetSpacing = 1 * 60;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void economics_blockTargetSpacing_absent_leaves_nPowTargetSpacing_untouched()
    {
        BuildBaseTree();
        // Explicitly clear economics so the knob is absent regardless of the sample content.
        CoinSpec spec = LoadRecipe() with { Economics = null };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Original value is preserved in all three network regions.
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.nPowTargetSpacing = 1 * 60;"));
    }

    // -------------------------------------------------------------------------
    // Economics knob: subsidyHalvingIntervalBlocks
    // -------------------------------------------------------------------------

    [Fact]
    public void economics_subsidyHalvingInterval_patches_nSubsidyHalvingInterval_per_network()
    {
        BuildBaseTree();
        CoinSpec spec = LoadRecipe() with
        {
            Economics = new EconomicsSpec(SubsidyHalvingIntervalBlocks: 1050000)
        };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // All three networks updated.
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.nSubsidyHalvingInterval = 1050000;"));
        // Original values gone.
        Assert.DoesNotContain("consensus.nSubsidyHalvingInterval = 2100000;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("consensus.nSubsidyHalvingInterval = 150;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void economics_subsidyHalvingInterval_absent_leaves_nSubsidyHalvingInterval_untouched()
    {
        BuildBaseTree();
        // Explicitly clear economics so the knob is absent regardless of the sample content.
        CoinSpec spec = LoadRecipe() with { Economics = null };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        Assert.Contains("consensus.nSubsidyHalvingInterval = 2100000;", chainparams, StringComparison.Ordinal);
        Assert.Contains("consensus.nSubsidyHalvingInterval = 150;", chainparams, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // Economics knob: initialBlockRewardSatoshis (validation.cpp)
    // -------------------------------------------------------------------------

    [Fact]
    public void economics_initialBlockReward_patches_GetBlockSubsidy_in_validation_cpp()
    {
        BuildBaseTree();
        CoinSpec spec = LoadRecipe() with
        {
            Economics = new EconomicsSpec(InitialBlockRewardSatoshis: 250000000000L)
        };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));

        Assert.Contains("CAmount nSubsidy = 250000000000;", validation, StringComparison.Ordinal);
        Assert.DoesNotContain("CAmount nSubsidy = 5000 * COIN;", validation, StringComparison.Ordinal);
    }

    [Fact]
    public void economics_initialBlockReward_absent_leaves_validation_cpp_untouched()
    {
        BuildBaseTree();
        // Explicitly clear economics so the knob is absent regardless of the sample content.
        CoinSpec spec = LoadRecipe() with { Economics = null };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));

        // The fixture's original literal is unchanged.
        Assert.Contains("CAmount nSubsidy = 5000 * COIN;", validation, StringComparison.Ordinal);
    }

    [Fact]
    public void economics_initialBlockReward_no_op_when_validation_cpp_absent()
    {
        // Build a base tree WITHOUT validation.cpp to verify the no-op path.
        BuildBaseTree(includeValidation: false);
        CoinSpec spec = LoadRecipe() with
        {
            Economics = new EconomicsSpec(InitialBlockRewardSatoshis: 100000000L)
        };

        GenerationResult result = Run(spec);

        // Should still succeed (validation.cpp absent is acceptable — the generator skips it).
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
    }

    // -------------------------------------------------------------------------
    // Difficulty knobs
    // -------------------------------------------------------------------------

    [Fact]
    public void difficulty_powTargetTimespan_patches_nPowTargetTimespan_per_network()
    {
        BuildBaseTree();
        CoinSpec spec = LoadRecipe() with
        {
            Difficulty = new DifficultySpec(PowTargetTimespanSeconds: 86400)
        };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        Assert.Equal(3, CountOccurrences(chainparams, "consensus.nPowTargetTimespan = 86400;"));
        // Original compound expression gone.
        Assert.DoesNotContain("consensus.nPowTargetTimespan = 2016 * 60;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void difficulty_powTargetTimespan_absent_leaves_nPowTargetTimespan_untouched()
    {
        BuildBaseTree();
        // Explicitly clear difficulty so the knob is absent regardless of the sample content.
        CoinSpec spec = LoadRecipe() with { Difficulty = null };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        Assert.Equal(3, CountOccurrences(chainparams, "consensus.nPowTargetTimespan = 2016 * 60; // 1.4 days"));
    }

    [Fact]
    public void difficulty_allowMinDifficultyBlocks_patches_fPowAllowMinDifficultyBlocks()
    {
        BuildBaseTree();
        // Set all networks to false — testnet/regtest change from true, mainnet stays same (false->false = no-op).
        CoinSpec spec = LoadRecipe() with
        {
            Difficulty = new DifficultySpec(AllowMinDifficultyBlocks: false)
        };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // All three should be false now.
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = false;"));
        Assert.DoesNotContain("consensus.fPowAllowMinDifficultyBlocks = true;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void difficulty_allowMinDifficultyBlocks_absent_leaves_fPowAllowMinDifficultyBlocks_untouched()
    {
        BuildBaseTree();
        // Explicitly clear difficulty so the knob is absent regardless of the sample content.
        CoinSpec spec = LoadRecipe() with { Difficulty = null };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Fixture values: mainnet=false (tab-indented), testnet=true, regtest=true.
        Assert.Equal(1, CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = false;"));
        Assert.Equal(2, CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = true;"));
    }

    [Fact]
    public void difficulty_noRetargeting_patches_fPowNoRetargeting()
    {
        BuildBaseTree();
        // Set all networks to noRetargeting=false (regtest was true in the fixture).
        CoinSpec spec = LoadRecipe() with
        {
            Difficulty = new DifficultySpec(NoRetargeting: false)
        };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // All three should now be false.
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.fPowNoRetargeting = false;"));
        Assert.DoesNotContain("consensus.fPowNoRetargeting = true;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void difficulty_noRetargeting_absent_leaves_fPowNoRetargeting_untouched()
    {
        BuildBaseTree();
        // Explicitly clear difficulty so the knob is absent regardless of the sample content.
        CoinSpec spec = LoadRecipe() with { Difficulty = null };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Fixture: main=false, testnet=false, regtest=true.
        Assert.Equal(2, CountOccurrences(chainparams, "consensus.fPowNoRetargeting = false;"));
        Assert.Equal(1, CountOccurrences(chainparams, "consensus.fPowNoRetargeting = true;"));
    }

    // -------------------------------------------------------------------------
    // Checkpointing knob: static checkpoints
    // -------------------------------------------------------------------------

    [Fact]
    public void checkpointing_static_replaces_checkpointData_for_main_and_testnet()
    {
        BuildBaseTree();
        CoinSpec spec = LoadRecipe() with
        {
            Checkpointing = new CheckpointingSpec(
                Static: [
                    new CheckpointSpec(1000, "0000000000000000000000000000000000000000000000000000000000000001"),
                    new CheckpointSpec(2000, "0000000000000000000000000000000000000000000000000000000000000002")
                ])
        };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Both recipe checkpoints appear twice (main AND testnet).
        Assert.Equal(2, CountOccurrences(chainparams,
            "{ 1000, uint256S(\"0x0000000000000000000000000000000000000000000000000000000000000001\")},"));
        Assert.Equal(2, CountOccurrences(chainparams,
            "{ 2000, uint256S(\"0x0000000000000000000000000000000000000000000000000000000000000002\")},"));

        // Original Ravencoin mainnet/testnet checkpoint heights are gone.
        Assert.DoesNotContain("535721", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("697376", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("{ 225,", chainparams, StringComparison.Ordinal);

        // Regtest always has an empty checkpoint block — static entries do NOT apply to regtest.
        int regtestIdx = chainparams.IndexOf("class CRegTestParams", StringComparison.Ordinal);
        string regtestRegion = chainparams[regtestIdx..];
        Assert.Contains("checkpointData = (CCheckpointData)", regtestRegion, StringComparison.Ordinal);
        // Verify the recipe checkpoint heights are absent from the regtest checkpoint block.
        Assert.DoesNotContain("{ 1000, uint256S", regtestRegion, StringComparison.Ordinal);
        Assert.DoesNotContain("{ 2000, uint256S", regtestRegion, StringComparison.Ordinal);
    }

    [Fact]
    public void checkpointing_static_absent_leaves_checkpointData_untouched()
    {
        BuildBaseTree();
        // Explicitly clear checkpointing so the knob is absent regardless of the sample content.
        CoinSpec spec = LoadRecipe() with { Checkpointing = null };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Original mainnet checkpoint heights are preserved.
        Assert.Contains("535721", chainparams, StringComparison.Ordinal);
        Assert.Contains("697376", chainparams, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // All knobs combined
    // -------------------------------------------------------------------------

    [Fact]
    public void all_knobs_combined_produce_a_fully_patched_tree()
    {
        BuildBaseTree();
        CoinSpec spec = LoadRecipe() with
        {
            Economics = new EconomicsSpec(
                BlockTargetSpacingSeconds: 120,
                SubsidyHalvingIntervalBlocks: 840000,
                InitialBlockRewardSatoshis: 1000000000L),
            Difficulty = new DifficultySpec(
                PowTargetTimespanSeconds: 120 * 2016,
                AllowMinDifficultyBlocks: false,
                NoRetargeting: false),
            Checkpointing = new CheckpointingSpec(
                Static: [new CheckpointSpec(500, "abcdef1234567890abcdef1234567890abcdef1234567890abcdef1234567890")])
        };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));

        // Economics
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.nPowTargetSpacing = 120;"));
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.nSubsidyHalvingInterval = 840000;"));
        Assert.Contains("CAmount nSubsidy = 1000000000;", validation, StringComparison.Ordinal);

        // Difficulty
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.nPowTargetTimespan = 241920;"));
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = false;"));
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.fPowNoRetargeting = false;"));

        // Checkpoints in main + testnet.
        Assert.Equal(2, CountOccurrences(chainparams,
            "{ 500, uint256S(\"0xabcdef1234567890abcdef1234567890abcdef1234567890abcdef1234567890\")},"));

        // Genesis loops still injected (knobs must not disturb genesis work).
        Assert.Equal(3, CountOccurrences(chainparams, "GENESISMINE"));
    }

    [Fact]
    public void seed_nodes_are_injected_with_ravencoin_seedspec6_anchor()
    {
        BuildBaseTree();
        string[] seeds = ["149.36.0.45", "node.example.com"];
        CoinSpec baseSpec = LoadRecipe();
        var nets = new Dictionary<string, NetworkSpec>(baseSpec.Networks, StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = baseSpec.Networks["main"] with { SeedNodes = seeds },
        };
        CoinSpec spec = baseSpec with { Networks = nets };

        GenerationResult result = Run(spec);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        // Ravencoin uses the two-arg emplace_back; configured main seeds injected.
        Assert.Contains("vSeeds.emplace_back(\"149.36.0.45\", false);", chainparams, StringComparison.Ordinal);
        Assert.Contains("vSeeds.emplace_back(\"node.example.com\", false);", chainparams, StringComparison.Ordinal);
        // The main SeedSpec6 fixed-seeds assignment was replaced; testnet (no seeds) is untouched.
        Assert.DoesNotContain("SeedSpec6>(pnSeed6_main", chainparams, StringComparison.Ordinal);
        Assert.Contains("SeedSpec6>(pnSeed6_test", chainparams, StringComparison.Ordinal);
    }

    private GenerationResult Run(CoinSpec spec)
    {
        var gen = new RavencoinTokenGenerator();
        // The Token generator never invokes the hash algorithm (genesis is daemon-mined), so any
        // IHashAlgorithm is a valid placeholder for the context.
        var context = new GenerationContext(_baseTree, _outDir, new Sha256dAlgorithm());
        return gen.Generate(spec, context);
    }

    private void BuildBaseTree(bool includeValidation = true)
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        string srcDir = Path.Combine(_baseTree, "src");
        Directory.CreateDirectory(srcDir);
        File.Copy(Path.Combine(fixtures, "chainparams.cpp"), Path.Combine(srcDir, "chainparams.cpp"));
        File.Copy(Path.Combine(fixtures, "Makefile.am"), Path.Combine(srcDir, "Makefile.am"));
        if (includeValidation)
        {
            File.Copy(Path.Combine(fixtures, "validation.cpp"), Path.Combine(srcDir, "validation.cpp"));
        }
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
