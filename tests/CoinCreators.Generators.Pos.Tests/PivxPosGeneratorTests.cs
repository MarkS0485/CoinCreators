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
        Directory.CreateDirectory(Path.Combine(_baseTree, "src", "consensus"));
        File.Copy(
            Path.Combine(fixtures, "chainparams.cpp"),
            Path.Combine(_baseTree, "src", "chainparams.cpp"));
        File.Copy(
            Path.Combine(fixtures, "Makefile.am"),
            Path.Combine(_baseTree, "src", "Makefile.am"));
        File.Copy(
            Path.Combine(fixtures, "validation.cpp"),
            Path.Combine(_baseTree, "src", "validation.cpp"));
        File.Copy(
            Path.Combine(fixtures, "consensus", "consensus.h"),
            Path.Combine(_baseTree, "src", "consensus", "consensus.h"));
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
    public void seed_nodes_are_injected_with_pivx_two_arg_form()
    {
        string[] seeds = ["149.36.0.45", "node.example.com"];
        CoinSpec baseSpec = MoonStakeSpec();
        var nets = new Dictionary<string, NetworkSpec>(baseSpec.Networks, StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = baseSpec.Networks["main"] with { SeedNodes = seeds },
        };
        CoinSpec spec = baseSpec with { Networks = nets };

        GenerationResult result = new PivxPosGenerator().Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        // PIVX emplace_back takes (host, supportsServiceBitsFiltering) — emitted with false.
        Assert.Contains("vSeeds.emplace_back(\"149.36.0.45\", false);", chainparams, StringComparison.Ordinal);
        Assert.Contains("vSeeds.emplace_back(\"node.example.com\", false);", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("std::begin(chainparams_seed_main)", chainparams, StringComparison.Ordinal);
        // Testnet configured no seeds, so its base fixed-seeds line is untouched.
        Assert.Contains("std::begin(chainparams_seed_test)", chainparams, StringComparison.Ordinal);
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

        // Genesis output pubkey hex replaced with the recipe value (still inside the
        // ParseHex(...) << OP_CHECKSIG construct); the full base PIVX pubkey is gone.
        Assert.Contains(
            "ParseHex(\"04a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f901\") << OP_CHECKSIG",
            chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "04c10e83b2703ccf322f7dbd62dd5855ac7c10bd055814ce121ba32607d573b8810c02c0582aed05b4deb9c4b77b26d92428c61256cd42774babea0a073b2ed0c9",
            chainparams, StringComparison.Ordinal);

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

        // PoS pulled to 201 on mainnet (the UPGRADE_POS activation 259201 is gone; the checkpoint
        // entry for that height may still be present in mapCheckpoints but is harmless).
        Assert.Contains("consensus.vUpgrades[Consensus::UPGRADE_POS].nActivationHeight           = 201;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("UPGRADE_POS].nActivationHeight           = 259201;", chainparams, StringComparison.Ordinal);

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

        // Prefix-based (not suffix-enumerated): an arbitrary automake suffix like _LIBTOOLFLAGS is
        // renamed too, so the rename is COMPLETE for the renamed program.
        Assert.Contains("moonstaked_LIBTOOLFLAGS = $(AM_LIBTOOLFLAGS)", makefile, StringComparison.Ordinal);

        // Old program identifiers are gone.
        Assert.DoesNotContain("pivxd_SOURCES", makefile, StringComparison.Ordinal);
        Assert.DoesNotContain("pivx_cli_SOURCES", makefile, StringComparison.Ordinal);
        Assert.DoesNotContain("bin_PROGRAMS += pivxd", makefile, StringComparison.Ordinal);

        // CONSISTENCY: no stray old-prefix automake variable survives for any renamed program.
        Assert.False(HasLineLeadingPrefix(makefile, "pivxd_"), $"stray pivxd_* variable remains:\n{makefile}");
        Assert.False(HasLineLeadingPrefix(makefile, "pivx_cli_"), $"stray pivx_cli_* variable remains:\n{makefile}");
        Assert.False(HasLineLeadingPrefix(makefile, "pivx_tx_"), $"stray pivx_tx_* variable remains:\n{makefile}");

        // Source filenames (.cpp/.rc) are intentionally left unchanged.
        Assert.Contains("pivxd.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("pivxd-res.rc", makefile, StringComparison.Ordinal);

        // pivx-wallet is left alone (not part of the daemon/cli/tx triple): its bin_PROGRAMS entry AND
        // its per-program variables keep the original prefix.
        Assert.Contains("bin_PROGRAMS += pivx-wallet", makefile, StringComparison.Ordinal);
        Assert.Contains("pivx_wallet_SOURCES = pivx-wallet.cpp", makefile, StringComparison.Ordinal);
        Assert.Contains("pivx_wallet_LDADD = $(LIBBITCOIN_WALLET)", makefile, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------------------------
    // Economics knob tests
    // -----------------------------------------------------------------------------------------

    [Fact]
    public void economics_block_spacing_patches_nTargetSpacing_all_networks()
    {
        // Anchor: "consensus.nTargetSpacing = 1 * 60;" in each network region.
        CoinSpec spec = MoonStakeSpec() with
        {
            Economics = new EconomicsSpec(BlockTargetSpacingSeconds: 120),
        };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // All three network regions must have the patched value; the original "1 * 60" is gone.
        Assert.DoesNotContain("consensus.nTargetSpacing = 1 * 60;", chainparams, StringComparison.Ordinal);
        int count = CountOccurrences(chainparams, "consensus.nTargetSpacing = 120;");
        Assert.Equal(3, count);
    }

    [Fact]
    public void economics_block_spacing_null_leaves_nTargetSpacing_unchanged()
    {
        CoinSpec spec = MoonStakeSpec() with { Economics = null };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        // Original value survives (all 3 networks).
        int count = CountOccurrences(chainparams, "consensus.nTargetSpacing = 1 * 60;");
        Assert.Equal(3, count);
    }

    [Fact]
    public void economics_initial_reward_patches_get_block_value()
    {
        // Anchor: entire GetBlockValue body in src/validation.cpp.
        // Anchor string: "CAmount GetBlockValue(int nHeight)\n{\n    // Set V5.5 upgrade..."
        CoinSpec spec = MoonStakeSpec() with
        {
            Economics = new EconomicsSpec(InitialBlockRewardSatoshis: 10_000_000_000L),
        };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));

        // Original PIVX waterfall is gone.
        Assert.DoesNotContain("UPGRADE_V5_5", validation, StringComparison.Ordinal);
        Assert.DoesNotContain("return 250 * COIN;", validation, StringComparison.Ordinal);
        Assert.DoesNotContain("return 45 * COIN;", validation, StringComparison.Ordinal);

        // Simplified body present with the configured satoshi value.
        Assert.Contains("return 10000000000;  // base reward (satoshis)", validation, StringComparison.Ordinal);
        // Premine height 1 preserved.
        Assert.Contains("if (nHeight == 1) return 60001 * COIN;  // premine", validation, StringComparison.Ordinal);
    }

    [Fact]
    public void economics_initial_reward_null_leaves_get_block_value_unchanged()
    {
        CoinSpec spec = MoonStakeSpec() with { Economics = null };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));

        // Original waterfall still present.
        Assert.Contains("UPGRADE_V5_5", validation, StringComparison.Ordinal);
        Assert.Contains("return 250 * COIN;", validation, StringComparison.Ordinal);
    }

    [Fact]
    public void economics_max_money_patches_nMaxMoneyOut_all_networks()
    {
        // Anchors: "consensus.nMaxMoneyOut = 21000000 * COIN;" (main+testnet),
        //          "consensus.nMaxMoneyOut = 43199500 * COIN;" (regtest).
        CoinSpec spec = MoonStakeSpec() with
        {
            Economics = new EconomicsSpec(MaxMoneySatoshis: 42_000_000L * 100_000_000L),
        };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Original values gone, new value present in all three regions.
        Assert.DoesNotContain("nMaxMoneyOut = 21000000 * COIN;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("nMaxMoneyOut = 43199500 * COIN;", chainparams, StringComparison.Ordinal);
        int count = CountOccurrences(chainparams, "consensus.nMaxMoneyOut = 4200000000000000;");
        Assert.Equal(3, count);
    }

    [Fact]
    public void economics_max_money_null_leaves_nMaxMoneyOut_unchanged()
    {
        CoinSpec spec = MoonStakeSpec() with { Economics = null };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        Assert.Contains("consensus.nMaxMoneyOut = 21000000 * COIN;", chainparams, StringComparison.Ordinal);
        Assert.Contains("consensus.nMaxMoneyOut = 43199500 * COIN;", chainparams, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------------------------
    // Difficulty knob tests
    // -----------------------------------------------------------------------------------------

    [Fact]
    public void difficulty_allow_min_diff_patches_fPowAllowMinDifficultyBlocks()
    {
        // Original: main=false, testnet=true, regtest=true.
        // Set all to false — main stays false (noop), testnet+regtest flip to false.
        CoinSpec spec = MoonStakeSpec() with
        {
            Difficulty = new DifficultySpec(AllowMinDifficultyBlocks: false),
        };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // All three regions now have = false.
        int falseCount = CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = false;");
        Assert.Equal(3, falseCount);
        Assert.DoesNotContain("consensus.fPowAllowMinDifficultyBlocks = true;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void difficulty_allow_min_diff_null_leaves_fPowAllowMinDifficultyBlocks_unchanged()
    {
        CoinSpec spec = MoonStakeSpec() with { Difficulty = null };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        // Original: main=false, testnet=true, regtest=true.
        Assert.Contains("consensus.fPowAllowMinDifficultyBlocks = false;", chainparams, StringComparison.Ordinal);
        int trueCount = CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = true;");
        Assert.Equal(2, trueCount);
    }

    [Fact]
    public void difficulty_no_retargeting_patches_fPowNoRetargeting()
    {
        // Original: main=false, testnet=false, regtest=true.
        // Set all to true — main+testnet flip to true, regtest stays true (noop).
        CoinSpec spec = MoonStakeSpec() with
        {
            Difficulty = new DifficultySpec(NoRetargeting: true),
        };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        int trueCount = CountOccurrences(chainparams, "consensus.fPowNoRetargeting = true;");
        Assert.Equal(3, trueCount);
        Assert.DoesNotContain("consensus.fPowNoRetargeting = false;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void difficulty_no_retargeting_null_leaves_fPowNoRetargeting_unchanged()
    {
        CoinSpec spec = MoonStakeSpec() with { Difficulty = null };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        // Original: main=false, testnet=false, regtest=true.
        int falseCount = CountOccurrences(chainparams, "consensus.fPowNoRetargeting = false;");
        Assert.Equal(2, falseCount);
        Assert.Contains("consensus.fPowNoRetargeting = true;", chainparams, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------------------------
    // Checkpointing knob tests
    // -----------------------------------------------------------------------------------------

    [Fact]
    public void checkpointing_static_replaces_mapCheckpoints_main()
    {
        // Anchor: "static MapCheckpoints mapCheckpoints = {" ... CCheckpointData data struct.
        var spec = MoonStakeSpec() with
        {
            Checkpointing = new CheckpointingSpec(
                Static:
                [
                    new CheckpointSpec(1000, "abc123"),
                    new CheckpointSpec(2000, "def456"),
                ]),
        };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Recipe checkpoints present.
        Assert.Contains("{1000, uint256S(\"abc123\")},", chainparams, StringComparison.Ordinal);
        Assert.Contains("{2000, uint256S(\"def456\")},", chainparams, StringComparison.Ordinal);

        // Original PIVX mainnet checkpoints gone.
        Assert.DoesNotContain("1c9121bf9329a6234bfd1ea2d91515f19cd96990725265253f4b164283ade5dd", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("f31e381eedb0ed3ed65fcc98cc71f36012bee32e8efd017c4f9fb0620fd35f6b", chainparams, StringComparison.Ordinal);

        // Testnet/regtest stubs untouched.
        Assert.Contains("mapCheckpointsTestnet", chainparams, StringComparison.Ordinal);
        Assert.Contains("mapCheckpointsRegtest", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void checkpointing_static_null_leaves_mapCheckpoints_unchanged()
    {
        CoinSpec spec = MoonStakeSpec() with { Checkpointing = null };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        // Original PIVX mainnet checkpoints still present.
        Assert.Contains("1c9121bf9329a6234bfd1ea2d91515f19cd96990725265253f4b164283ade5dd", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void checkpointing_max_reorg_depth_patches_consensus_h()
    {
        // Anchor: "static const int DEFAULT_MAX_REORG_DEPTH = 100;" in src/consensus/consensus.h.
        var spec = MoonStakeSpec() with
        {
            Checkpointing = new CheckpointingSpec(Static: [], MaxReorgDepth: 50),
        };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string consensusH = File.ReadAllText(Path.Combine(_outDir, "src", "consensus", "consensus.h"));

        Assert.Contains("static const int DEFAULT_MAX_REORG_DEPTH = 50;", consensusH, StringComparison.Ordinal);
        Assert.DoesNotContain("DEFAULT_MAX_REORG_DEPTH = 100;", consensusH, StringComparison.Ordinal);
    }

    [Fact]
    public void checkpointing_max_reorg_depth_null_leaves_consensus_h_unchanged()
    {
        CoinSpec spec = MoonStakeSpec() with { Checkpointing = null };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string consensusH = File.ReadAllText(Path.Combine(_outDir, "src", "consensus", "consensus.h"));
        Assert.Contains("static const int DEFAULT_MAX_REORG_DEPTH = 100;", consensusH, StringComparison.Ordinal);
    }

    [Fact]
    public void all_knobs_together_produce_valid_generation()
    {
        // Exercise all implemented knobs in a single generate call.
        var spec = MoonStakeSpec() with
        {
            Economics = new EconomicsSpec(
                BlockTargetSpacingSeconds: 60,
                InitialBlockRewardSatoshis: 5_000_000_000L,
                MaxMoneySatoshis: 21_000_000L * 100_000_000L),
            Difficulty = new DifficultySpec(
                AllowMinDifficultyBlocks: false,
                NoRetargeting: false),
            Checkpointing = new CheckpointingSpec(
                Static: [new CheckpointSpec(500, "deadbeef")],
                MaxReorgDepth: 200),
        };
        var gen = new PivxPosGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));
        string consensusH = File.ReadAllText(Path.Combine(_outDir, "src", "consensus", "consensus.h"));

        // Spacing patched (60 seconds = same as original 1*60, but as a literal int).
        int spacingCount = CountOccurrences(chainparams, "consensus.nTargetSpacing = 60;");
        Assert.Equal(3, spacingCount);

        // Reward patched.
        Assert.Contains("return 5000000000;  // base reward (satoshis)", validation, StringComparison.Ordinal);

        // MaxMoney patched (21_000_000 * 100_000_000 = 2_100_000_000_000_000).
        int maxMoneyCount = CountOccurrences(chainparams, "consensus.nMaxMoneyOut = 2100000000000000;");
        Assert.Equal(3, maxMoneyCount);

        // AllowMinDiff patched (all false).
        int falseMinDiff = CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = false;");
        Assert.Equal(3, falseMinDiff);

        // NoRetargeting patched (all false).
        int falseNoRetarget = CountOccurrences(chainparams, "consensus.fPowNoRetargeting = false;");
        Assert.Equal(3, falseNoRetarget);

        // Static checkpoint.
        Assert.Contains("{500, uint256S(\"deadbeef\")},", chainparams, StringComparison.Ordinal);

        // MaxReorgDepth.
        Assert.Contains("static const int DEFAULT_MAX_REORG_DEPTH = 200;", consensusH, StringComparison.Ordinal);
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

    private static int CountOccurrences(string haystack, string needle)
    {
        if (needle.Length == 0) return 0;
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
