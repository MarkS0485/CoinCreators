using Forge.Algorithms;
using Forge.Core;
using Xunit;

namespace Forge.Generators.Masternode.Tests;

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
        File.Copy(
            Path.Combine(fixtures, "validation.cpp"),
            Path.Combine(_baseTree, "src", "validation.cpp"));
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
    public void seed_nodes_are_injected_into_configured_network_only()
    {
        string[] seeds = ["149.36.0.45", "node.example.com"];
        CoinSpec baseSpec = MoonDashSpec();
        var nets = new Dictionary<string, NetworkSpec>(baseSpec.Networks, StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = baseSpec.Networks["main"] with { SeedNodes = seeds },
        };
        CoinSpec spec = baseSpec with { Networks = nets };

        GenerationResult result = new DashMasternodeGenerator().Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));
        // Configured main seeds injected and the base main fixed-seeds assignment replaced.
        Assert.Contains("vSeeds.emplace_back(\"149.36.0.45\");", chainparams, StringComparison.Ordinal);
        Assert.Contains("vSeeds.emplace_back(\"node.example.com\");", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("std::begin(chainparams_seed_main)", chainparams, StringComparison.Ordinal);
        // Testnet configured no seeds, so its base fixed-seeds line is untouched.
        Assert.Contains("std::begin(chainparams_seed_test)", chainparams, StringComparison.Ordinal);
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

        // No managed genesis constants  -  mined on the box.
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

    // -----------------------------------------------------------------------
    // Economics knob tests
    // -----------------------------------------------------------------------

    [Fact]
    public void economics_block_spacing_set__patches_all_four_networks()
    {
        CoinSpec spec = MoonDashSpec() with
        {
            Economics = new EconomicsSpec(BlockTargetSpacingSeconds: 60),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Four networks patched.
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.nPowTargetSpacing = 60; // recipe override"));

        // Original literal gone.
        Assert.DoesNotContain("consensus.nPowTargetSpacing = 2.5 * 60;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void economics_block_spacing_unset__leaves_original_intact()
    {
        CoinSpec spec = MoonDashSpec(); // no Economics knob
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // All four networks keep the Dash default spacing literal unchanged.
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.nPowTargetSpacing = 2.5 * 60; // Dash: 2.5 minutes"));
        Assert.DoesNotContain("recipe override", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void economics_subsidy_halving_interval_set__patches_all_four_networks()
    {
        CoinSpec spec = MoonDashSpec() with
        {
            Economics = new EconomicsSpec(SubsidyHalvingIntervalBlocks: 420480),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Four networks (main/testnet use 210240; devnet also 210240; regtest uses 150) all patched.
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.nSubsidyHalvingInterval = 420480;"));

        // Original values gone.
        Assert.DoesNotContain("consensus.nSubsidyHalvingInterval = 210240;", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("consensus.nSubsidyHalvingInterval = 150;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void economics_subsidy_halving_interval_unset__leaves_original_intact()
    {
        CoinSpec spec = MoonDashSpec();
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Three main/testnet/devnet networks keep 210240; regtest keeps 150.
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.nSubsidyHalvingInterval = 210240;"));
        Assert.Equal(1, CountOccurrences(chainparams, "consensus.nSubsidyHalvingInterval = 150;"));
    }

    // -----------------------------------------------------------------------
    // Difficulty knob tests
    // -----------------------------------------------------------------------

    [Fact]
    public void difficulty_pow_target_timespan_set__patches_all_four_networks()
    {
        CoinSpec spec = MoonDashSpec() with
        {
            Difficulty = new DifficultySpec(PowTargetTimespanSeconds: 3600),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        Assert.Equal(4, CountOccurrences(chainparams, "consensus.nPowTargetTimespan = 3600; // recipe override"));
        Assert.DoesNotContain("consensus.nPowTargetTimespan = 24 * 60 * 60;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void difficulty_pow_target_timespan_unset__leaves_original_intact()
    {
        CoinSpec spec = MoonDashSpec();
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        Assert.Equal(4, CountOccurrences(chainparams, "consensus.nPowTargetTimespan = 24 * 60 * 60; // Dash: 1 day"));
    }

    [Fact]
    public void difficulty_allow_min_difficulty_set_false__patches_testnet_devnet_regtest()
    {
        // The base fixture has fPowAllowMinDifficultyBlocks = true on testnet/devnet/regtest
        // and false on mainnet. Setting it to false via the recipe should change all four.
        CoinSpec spec = MoonDashSpec() with
        {
            Difficulty = new DifficultySpec(AllowMinDifficultyBlocks: false),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // All four networks now have false.
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = false;"));
        Assert.DoesNotContain("consensus.fPowAllowMinDifficultyBlocks = true;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void difficulty_allow_min_difficulty_set_true__patches_mainnet()
    {
        // mainnet base has false; setting recipe to true should flip it on all networks.
        CoinSpec spec = MoonDashSpec() with
        {
            Difficulty = new DifficultySpec(AllowMinDifficultyBlocks: true),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        Assert.Equal(4, CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = true;"));
        Assert.DoesNotContain("consensus.fPowAllowMinDifficultyBlocks = false;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void difficulty_allow_min_difficulty_unset__leaves_original_intact()
    {
        CoinSpec spec = MoonDashSpec();
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Base: mainnet = false; testnet/devnet/regtest = true.
        Assert.Equal(1, CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = false;"));
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = true;"));
    }

    [Fact]
    public void difficulty_no_retargeting_set_false__patches_regtest()
    {
        // Base: regtest = true, others = false. Setting recipe false should change all four.
        CoinSpec spec = MoonDashSpec() with
        {
            Difficulty = new DifficultySpec(NoRetargeting: false),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        Assert.Equal(4, CountOccurrences(chainparams, "consensus.fPowNoRetargeting = false;"));
        Assert.DoesNotContain("consensus.fPowNoRetargeting = true;", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void difficulty_no_retargeting_unset__leaves_original_intact()
    {
        CoinSpec spec = MoonDashSpec();
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Base: regtest = true; main/testnet/devnet = false.
        Assert.Equal(3, CountOccurrences(chainparams, "consensus.fPowNoRetargeting = false;"));
        Assert.Equal(1, CountOccurrences(chainparams, "consensus.fPowNoRetargeting = true;"));
    }

    // -----------------------------------------------------------------------
    // Checkpointing knob tests
    // -----------------------------------------------------------------------

    [Fact]
    public void checkpointing_static_set__replaces_checkpoint_map_in_all_networks()
    {
        var checkpoints = new List<CheckpointSpec>
        {
            new(1000, "000000aabbcc00000000000000000000000000000000000000000000000000aa"),
            new(2000, "000000aabbcc00000000000000000000000000000000000000000000000000bb"),
        };

        CoinSpec spec = MoonDashSpec() with
        {
            Checkpointing = new CheckpointingSpec(checkpoints),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Both recipe checkpoint entries appear in the output (four networks = 4 occurrences each).
        Assert.Equal(4, CountOccurrences(chainparams, "1000, uint256S(\"0x000000aabbcc00000000000000000000000000000000000000000000000000aa\")"));
        Assert.Equal(4, CountOccurrences(chainparams, "2000, uint256S(\"0x000000aabbcc00000000000000000000000000000000000000000000000000bb\")"));

        // Original Dash mainnet checkpoints gone.
        Assert.DoesNotContain("0x000000aaf0300f59f49bc3e970bad15c11f961fe2347accffff19d96ec9778e3", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("0x000000003b01809551952460744d5dbb8fcbd6cbae3c220267bf7fa43f837367", chainparams, StringComparison.Ordinal);

        // Original Dash testnet checkpoints gone.
        Assert.DoesNotContain("0x0000080b600e06f4c07880673f027210f9314575f5f875fafe51971e268b886a", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void checkpointing_static_unset__leaves_original_checkpoints_intact()
    {
        CoinSpec spec = MoonDashSpec(); // no Checkpointing knob
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // Original Dash mainnet checkpoints still present.
        Assert.Contains("0x000000aaf0300f59f49bc3e970bad15c11f961fe2347accffff19d96ec9778e3", chainparams, StringComparison.Ordinal);
        Assert.Contains("0x000000003b01809551952460744d5dbb8fcbd6cbae3c220267bf7fa43f837367", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void checkpointing_empty_static_list__leaves_original_checkpoints_intact()
    {
        // Static: empty list is treated as "unset"  -  no-op.
        CoinSpec spec = MoonDashSpec() with
        {
            Checkpointing = new CheckpointingSpec([]),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        Assert.Contains("0x000000aaf0300f59f49bc3e970bad15c11f961fe2347accffff19d96ec9778e3", chainparams, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // Combined knobs smoke test
    // -----------------------------------------------------------------------

    [Fact]
    public void all_implemented_knobs_set__all_patches_applied()
    {
        var checkpoints = new List<CheckpointSpec>
        {
            new(500, "0000000000000000000000000000000000000000000000000000000000000abc"),
        };

        CoinSpec spec = MoonDashSpec() with
        {
            Economics = new EconomicsSpec(
                BlockTargetSpacingSeconds: 120,
                SubsidyHalvingIntervalBlocks: 300000),
            Difficulty = new DifficultySpec(
                PowTargetTimespanSeconds: 7200,
                AllowMinDifficultyBlocks: false,
                NoRetargeting: false),
            Checkpointing = new CheckpointingSpec(checkpoints),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        Assert.Equal(4, CountOccurrences(chainparams, "consensus.nPowTargetSpacing = 120; // recipe override"));
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.nSubsidyHalvingInterval = 300000;"));
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.nPowTargetTimespan = 7200; // recipe override"));
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = false;"));
        Assert.Equal(4, CountOccurrences(chainparams, "consensus.fPowNoRetargeting = false;"));
        Assert.Equal(4, CountOccurrences(chainparams, "500, uint256S(\"0x0000000000000000000000000000000000000000000000000000000000000abc\")"));
    }

    // -----------------------------------------------------------------------
    // Masternode reward-split tests (src/validation.cpp)
    // -----------------------------------------------------------------------

    [Fact]
    public void reward_split_20_20_60__patches_both_validation_expressions()
    {
        // 20/20/60 (miner/gov/mn) reproduces the stock Dash split in spirit while exercising the patch:
        // gov=20 -> nSubsidy * 20 / 100, mn=60 -> blockValue * 60 / (60 + 20).
        CoinSpec spec = MoonDashSpec() with
        {
            Masternode = new MasternodeSpec(new RewardSplitSpec(MinerPercent: 20, GovernancePercent: 20, MasternodePercent: 60)),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));

        Assert.Contains("nSubsidy * 20 / 100", validation, StringComparison.Ordinal);
        Assert.Contains("blockValue * 60 / (60 + 20)", validation, StringComparison.Ordinal);
        Assert.Contains("// recipe reward-split override", validation, StringComparison.Ordinal);

        // Originals gone.
        Assert.DoesNotContain("nSubsidy / (fV20Active ? 5 : 10)", validation, StringComparison.Ordinal);
        Assert.DoesNotContain("blockValue * 3 / 4", validation, StringComparison.Ordinal);

        // validation.cpp reported as a generated file.
        Assert.Contains(result.Files, f => f.RelativePath == "src/validation.cpp");
    }

    [Fact]
    public void reward_split_25_15_60__patches_with_correct_arithmetic()
    {
        CoinSpec spec = MoonDashSpec() with
        {
            Masternode = new MasternodeSpec(new RewardSplitSpec(MinerPercent: 25, GovernancePercent: 15, MasternodePercent: 60)),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));

        Assert.Contains("nSubsidy * 15 / 100", validation, StringComparison.Ordinal);
        Assert.Contains("blockValue * 60 / (60 + 25)", validation, StringComparison.Ordinal);

        Assert.DoesNotContain("nSubsidy / (fV20Active ? 5 : 10)", validation, StringComparison.Ordinal);
        Assert.DoesNotContain("blockValue * 3 / 4", validation, StringComparison.Ordinal);
    }

    [Fact]
    public void reward_split_unset__leaves_validation_cpp_unchanged()
    {
        CoinSpec spec = MoonDashSpec(); // no Masternode block
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));

        // Original expressions intact; no override marker.
        Assert.Contains("nSubsidy / (fV20Active ? 5 : 10)", validation, StringComparison.Ordinal);
        Assert.Contains("blockValue * 3 / 4", validation, StringComparison.Ordinal);
        Assert.DoesNotContain("recipe reward-split override", validation, StringComparison.Ordinal);

        // validation.cpp NOT reported as a generated file when no split is requested.
        Assert.DoesNotContain(result.Files, f => f.RelativePath == "src/validation.cpp");
    }

    [Fact]
    public void reward_split_with_missing_validation_cpp__fails_loud()
    {
        // Remove validation.cpp from the base tree to prove the generator errors rather than skipping.
        File.Delete(Path.Combine(_baseTree, "src", "validation.cpp"));

        CoinSpec spec = MoonDashSpec() with
        {
            Masternode = new MasternodeSpec(new RewardSplitSpec(MinerPercent: 20, GovernancePercent: 20, MasternodePercent: 60)),
        };
        var gen = new DashMasternodeGenerator();

        GenerationResult result = gen.Generate(spec, Context(_baseTree, _outDir));
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == "patch");
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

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
