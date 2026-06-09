using CoinCreators.Algorithms;
using CoinCreators.Core;
using CoinCreators.Generators.Pow;
using CoinCreators.Genesis;
using Xunit;

namespace CoinCreators.Generators.Tests;

public sealed class BitcoinPowGeneratorTests : IDisposable
{
    private readonly string _repoRoot = FindRepoRoot();
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "coincreators-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void generates_a_patched_bitcoin_tree_with_freshly_mined_genesis()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec spec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "kernel", "chainparams.cpp"));

        // Independently re-mine the mainnet genesis and assert the generator wrote the same hash.
        NetworkSpec main = spec.Networks["main"];
        GenesisConstants expected = GenesisMiner.Mine(
            new GenesisParameters(
                spec.Identity.PszTimestamp,
                Convert.FromHexString(spec.Identity.GenesisPubKeyHex),
                spec.GenesisRewardSatoshis,
                main.NTime,
                main.ParseNBits(),
                1),
            new Sha256dAlgorithm());

        Assert.Equal(expected.BlockHashHex, result.Genesis["main"].BlockHashHex);
        Assert.Contains($"uint256{{\"{expected.BlockHashHex}\"}}", chainparams, StringComparison.Ordinal);
        Assert.Contains($"uint256{{\"{expected.MerkleRootHex}\"}}", chainparams, StringComparison.Ordinal);

        // Identity changes applied to mainnet.
        Assert.Contains("MoonCoin 08/Jun/2026", chainparams, StringComparison.Ordinal);
        Assert.Contains("nDefaultPort = 9333;", chainparams, StringComparison.Ordinal);
        Assert.Contains("bech32_hrp = \"moon\";", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[3] = 0x41;", chainparams, StringComparison.Ordinal);
        Assert.Contains("consensus.powLimit = uint256{\"00000ffff0000000000000000000000000000000000000000000000000000000\"};", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("chainparams_seed_main", chainparams, StringComparison.Ordinal);

        // testnet4 uses its own coinbase message, so it stays vanilla Bitcoin.
        Assert.Contains("uint256{\"00000000da84f2bafbbc53dee25a72ae507ff4914b867c565be350b0da8bf043\"}", chainparams, StringComparison.Ordinal);

        // signet shares the genesis helper, so its asserts MUST be rewritten (else the daemon
        // aborts at startup). The original signet genesis hash must be gone.
        Assert.DoesNotContain("00000008819873e925422c1ff0f99f7cc9bbb232af63a077a480a3633bee1ef6", chainparams, StringComparison.Ordinal);

        // RPC ports patched.
        string basecpp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparamsbase.cpp"));
        Assert.Contains("CBaseChainParams>(\"\", 9332)", basecpp, StringComparison.Ordinal);
        Assert.Contains("CBaseChainParams>(\"regtest\", 19443)", basecpp, StringComparison.Ordinal);

        // Machine-readable genesis.json agrees with the result.
        string genesisJson = File.ReadAllText(Path.Combine(_outDir, "genesis.json"));
        Assert.Contains(result.Genesis["regtest"].BlockHashHex, genesisJson, StringComparison.Ordinal);
    }

    [Fact]
    public void brands_executables_conf_and_datadirs_from_the_default_recipe()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec spec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        // Default (MoonCoin) branding => mooncoin.
        string cmake = File.ReadAllText(Path.Combine(_outDir, "src", "CMakeLists.txt"));
        Assert.Contains("OUTPUT_NAME \"mooncoind\"", cmake, StringComparison.Ordinal);
        Assert.Contains("OUTPUT_NAME \"mooncoin-cli\"", cmake, StringComparison.Ordinal);
        // CMake target names are unchanged so `--target bitcoind` still works.
        Assert.Contains("add_executable(bitcoind", cmake, StringComparison.Ordinal);
        Assert.Contains("add_executable(bitcoin-cli", cmake, StringComparison.Ordinal);

        string args = File.ReadAllText(Path.Combine(_outDir, "src", "common", "args.cpp"));
        Assert.Contains("\"mooncoin.conf\"", args, StringComparison.Ordinal);
        Assert.Contains("\".mooncoin\"", args, StringComparison.Ordinal);
        Assert.Contains("\"Library/Application Support/MoonCoin\"", args, StringComparison.Ordinal);
        Assert.Contains("/ \"MoonCoin\";", args, StringComparison.Ordinal); // Windows AppData dirs
        Assert.DoesNotContain("\"bitcoin.conf\"", args, StringComparison.Ordinal);
        Assert.DoesNotContain("\".bitcoin\"", args, StringComparison.Ordinal);
        // The descriptive comment line referencing ~/.bitcoin must NOT be patched.
        Assert.Contains("// Unix-like: ~/.bitcoin", args, StringComparison.Ordinal);
    }

    [Fact]
    public void deep_rebrands_user_facing_strings_without_touching_build_internals()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec spec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        // 1. Currency unit "BTC" -> "MOON" (shown on every amount).
        string feerate = File.ReadAllText(Path.Combine(_outDir, "src", "policy", "feerate.h"));
        Assert.Contains("const std::string CURRENCY_UNIT = \"MOON\";", feerate, StringComparison.Ordinal);
        Assert.DoesNotContain("\"BTC\"", feerate, StringComparison.Ordinal);
        // Guard: the include-guard macro and #include lines must be UNCHANGED.
        Assert.Contains("#ifndef BITCOIN_POLICY_FEERATE_H", feerate, StringComparison.Ordinal);
        Assert.Contains("#include <consensus/amount.h>", feerate, StringComparison.Ordinal);
        // CURRENCY_ATOM ("sat") is not a target and must remain.
        Assert.Contains("const std::string CURRENCY_ATOM = \"sat\";", feerate, StringComparison.Ordinal);

        // 2. Client display name "Bitcoin Core" -> "MoonCoin Core"; homepage URL -> placeholder.
        string cmake = File.ReadAllText(Path.Combine(_outDir, "CMakeLists.txt"));
        Assert.Contains("set(CLIENT_NAME \"MoonCoin Core\")", cmake, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Bitcoin Core\"", cmake, StringComparison.Ordinal);
        Assert.Contains("HOMEPAGE_URL \"https://mooncoin.org/\"", cmake, StringComparison.Ordinal);
        // Guard: the project() target identifier "BitcoinCore" must NOT be renamed.
        Assert.Contains("project(BitcoinCore", cmake, StringComparison.Ordinal);

        // 3. BIP21 URI scheme "bitcoin:" -> "mooncoin:" in the Qt GUI.
        string guiutil = File.ReadAllText(Path.Combine(_outDir, "src", "qt", "guiutil.cpp"));
        Assert.Contains("uri.scheme() != QString(\"mooncoin\")", guiutil, StringComparison.Ordinal);
        Assert.Contains("QString(\"mooncoin:%1\")", guiutil, StringComparison.Ordinal);
        Assert.DoesNotContain("QString(\"bitcoin\")", guiutil, StringComparison.Ordinal);
        Assert.DoesNotContain("QString(\"bitcoin:%1\")", guiutil, StringComparison.Ordinal);
        // Guard: include lines and the namespace/function identifiers must be UNCHANGED.
        Assert.Contains("#include <qt/guiutil.h>", guiutil, StringComparison.Ordinal);
        Assert.Contains("namespace GUIUtil", guiutil, StringComparison.Ordinal);
        Assert.Contains("bool parseBitcoinURI(", guiutil, StringComparison.Ordinal);
        Assert.Contains("QString formatBitcoinURI(", guiutil, StringComparison.Ordinal);

        // 4. BIP21 IPC prefix value "bitcoin:" -> "mooncoin:"; the variable name stays.
        string payment = File.ReadAllText(Path.Combine(_outDir, "src", "qt", "paymentserver.cpp"));
        Assert.Contains("const QString BITCOIN_IPC_PREFIX(\"mooncoin:\");", payment, StringComparison.Ordinal);
        Assert.DoesNotContain("BITCOIN_IPC_PREFIX(\"bitcoin:\")", payment, StringComparison.Ordinal);
        Assert.Contains("#include <qt/paymentserver.h>", payment, StringComparison.Ordinal);

        // The touched files are recorded in the result.
        Assert.Contains(result.Files, f => f.RelativePath == "src/policy/feerate.h");
        Assert.Contains(result.Files, f => f.RelativePath == "src/qt/guiutil.cpp");
        Assert.Contains(result.Files, f => f.RelativePath == "src/qt/paymentserver.cpp");
        Assert.Contains(result.Files, f => f.RelativePath == "CMakeLists.txt");
    }

    [Fact]
    public void deep_rebrand_tolerates_a_base_tree_missing_an_optional_gui_file()
    {
        // Copy the fixture base tree, delete an optional GUI file, and confirm generation still
        // succeeds (a missing file is skipped, not a hard failure).
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        string trimmedBase = Path.Combine(Path.GetTempPath(), "coincreators-base-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(baseTree, trimmedBase);
        try
        {
            File.Delete(Path.Combine(trimmedBase, "src", "qt", "paymentserver.cpp"));

            CoinSpec spec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));
            var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
            GenerationResult result = pipeline.Run(spec, trimmedBase, _outDir);

            Assert.True(result.Success, string.Join("; ", result.Diagnostics));
            // The present GUI file is still patched.
            string guiutil = File.ReadAllText(Path.Combine(_outDir, "src", "qt", "guiutil.cpp"));
            Assert.Contains("QString(\"mooncoin:%1\")", guiutil, StringComparison.Ordinal);
            // The absent file was simply not recorded.
            Assert.DoesNotContain(result.Files, f => f.RelativePath == "src/qt/paymentserver.cpp");
        }
        finally
        {
            if (Directory.Exists(trimmedBase))
            {
                Directory.Delete(trimmedBase, recursive: true);
            }
        }
    }

    [Fact]
    public void seed_nodes_are_injected_and_base_seeds_cleared()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec baseSpec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        string[] seeds = ["149.36.0.45", "seed.example.com"];
        NetworkSpec mainSeeded = baseSpec.Networks["main"] with { SeedNodes = seeds };
        var nets = new Dictionary<string, NetworkSpec>(baseSpec.Networks, StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = mainSeeded,
        };
        CoinSpec spec = baseSpec with { Networks = nets };

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "kernel", "chainparams.cpp"));
        // Configured seeds injected, and both the base's fixed AND DNS seeds dropped first.
        Assert.Contains("vFixedSeeds.clear();", chainparams, StringComparison.Ordinal);
        Assert.Contains("vSeeds.clear();", chainparams, StringComparison.Ordinal);
        Assert.Contains("vSeeds.emplace_back(\"149.36.0.45\");", chainparams, StringComparison.Ordinal);
        Assert.Contains("vSeeds.emplace_back(\"seed.example.com\");", chainparams, StringComparison.Ordinal);
    }

    // ---- Knob tests: economics / difficulty / checkpointing ----

    [Fact]
    public void economics_knobs_blockTargetSpacing_and_halvingInterval_patch_chainparams()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec baseSpec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        // Inject economics with spacing=120 and halvingInterval=420000.
        CoinSpec spec = baseSpec with
        {
            Economics = new EconomicsSpec(
                BlockTargetSpacingSeconds: 120,
                SubsidyHalvingIntervalBlocks: 420000)
        };

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "kernel", "chainparams.cpp"));

        // Spacing patched in main, testnet, and regtest (3 of our 3 networks).
        // Note: TestNet4 + SigNet are untouched and may still contain 10*60; we don't assert global absence.
        int spacingCount = CountOccurrences(chainparams, "consensus.nPowTargetSpacing = 120;");
        Assert.True(spacingCount >= 3, $"expected >=3 spacing=120 occurrences, found {spacingCount}");

        // Halving interval patched in main+testnet (210000→420000) and regtest (150→420000).
        // Note: TestNet4 + SigNet are untouched (210000 may still appear there).
        int halvingCount = CountOccurrences(chainparams, "consensus.nSubsidyHalvingInterval = 420000;");
        Assert.True(halvingCount >= 3, $"expected >=3 halvingInterval=420000 occurrences, found {halvingCount}");

        // Old values in main/testnet/regtest are gone (verify by checking the three patched regions
        // by extracting each class's section is out of scope; instead validate count dropped).
        // After patch: 210000 appears only in TestNet4+SigNet (2 occurrences), not in main/testnet.
        int remaining210k = CountOccurrences(chainparams, "consensus.nSubsidyHalvingInterval = 210000;");
        Assert.True(remaining210k <= 2, $"expected <=2 old 210000 occurrences (TestNet4+SigNet only), found {remaining210k}");
    }

    [Fact]
    public void economics_knobs_initialBlockReward_patches_validation()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec baseSpec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        // 25 BTC in satoshis = 2_500_000_000
        const long rewardSats = 2_500_000_000L;
        CoinSpec spec = baseSpec with
        {
            Economics = new EconomicsSpec(InitialBlockRewardSatoshis: rewardSats)
        };

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));

        // Original 50 * COIN line must be gone.
        Assert.DoesNotContain("CAmount nSubsidy = 50 * COIN;", validation, StringComparison.Ordinal);
        // New satoshi literal must be present.
        Assert.Contains("CAmount nSubsidy = 2500000000;", validation, StringComparison.Ordinal);

        // File was recorded as patched.
        Assert.Contains(result.Files, f => f.RelativePath == "src/validation.cpp");
    }

    [Fact]
    public void economics_knobs_maxMoney_patches_amount_h()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec baseSpec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        // 84 million coins in satoshis.
        const long maxMoneySats = 84_000_000L * 100_000_000L;
        CoinSpec spec = baseSpec with
        {
            Economics = new EconomicsSpec(MaxMoneySatoshis: maxMoneySats)
        };

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string amountH = File.ReadAllText(Path.Combine(_outDir, "src", "consensus", "amount.h"));

        // Original Bitcoin MAX_MONEY must be gone.
        Assert.DoesNotContain("21000000 * COIN", amountH, StringComparison.Ordinal);
        // New satoshi literal is present.
        Assert.Contains($"static constexpr CAmount MAX_MONEY = {maxMoneySats};", amountH, StringComparison.Ordinal);

        // File was recorded as patched.
        Assert.Contains(result.Files, f => f.RelativePath == "src/consensus/amount.h");
    }

    [Fact]
    public void difficulty_knobs_timespan_allowMinDiff_noRetarget_patch_chainparams()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec baseSpec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        CoinSpec spec = baseSpec with
        {
            Difficulty = new DifficultySpec(
                PowTargetTimespanSeconds: 3600,      // 1 hour retarget
                AllowMinDifficultyBlocks: false,      // override testnet/regtest defaults
                NoRetargeting: false)                 // override regtest default
        };

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "kernel", "chainparams.cpp"));

        // New timespan value appears in all three patched networks (main, testnet, regtest).
        int timespanCount = CountOccurrences(chainparams, "consensus.nPowTargetTimespan = 3600;");
        Assert.True(timespanCount >= 3, $"expected >=3 timespan=3600, got {timespanCount}");

        // Original two-weeks timespan now only in TestNet4 and SigNet (2 remaining, not in main/testnet).
        int remaining14day = CountOccurrences(chainparams, "consensus.nPowTargetTimespan = 14 * 24 * 60 * 60; // two weeks");
        Assert.True(remaining14day <= 2, $"expected <=2 old 14*24*60*60 (TestNet4+SigNet only), found {remaining14day}");

        // Original one-day timespan (regtest) should be gone (0 remaining).
        int remaining1day = CountOccurrences(chainparams, "consensus.nPowTargetTimespan = 24 * 60 * 60; // one day");
        Assert.Equal(0, remaining1day);

        // allowMinDifficultyBlocks=false patched in all 3; TestNet4+SigNet still have their own values.
        // The original "true" values in testnet + regtest must be gone.
        // After patch: testnet was true→false, regtest was true→false. TestNet4 had true and is NOT patched.
        // So "true" should still exist in TestNet4 only (1 occurrence).
        int allowMinTrue = CountOccurrences(chainparams, "consensus.fPowAllowMinDifficultyBlocks = true;");
        Assert.True(allowMinTrue <= 1, $"expected <=1 fPowAllowMinDifficultyBlocks=true (TestNet4 only), found {allowMinTrue}");

        // noRetargeting=false patched in regtest (was true→false).
        // Original regtest true value is gone.
        int noRetargetTrue = CountOccurrences(chainparams, "consensus.fPowNoRetargeting = true;");
        Assert.Equal(0, noRetargetTrue);
    }

    [Fact]
    public void checkpointing_static_replaces_checkpoint_data_in_all_three_networks()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec baseSpec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        CoinSpec spec = baseSpec with
        {
            Checkpointing = new CheckpointingSpec(
                Static: [
                    new CheckpointSpec(1000, "000000000000abcd1000000000000000000000000000000000000000000000aa"),
                    new CheckpointSpec(5000, "000000000000abcd5000000000000000000000000000000000000000000000bb"),
                ])
        };

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "kernel", "chainparams.cpp"));

        // Our checkpoint entries appear.
        Assert.Contains("1000, uint256{\"000000000000abcd1000000000000000000000000000000000000000000000aa\"}", chainparams, StringComparison.Ordinal);
        Assert.Contains("5000, uint256{\"000000000000abcd5000000000000000000000000000000000000000000000bb\"}", chainparams, StringComparison.Ordinal);

        // Original Bitcoin mainnet checkpoint entries are gone.
        Assert.DoesNotContain("0000000069e244f73d78e8fd29ba2fd2ed618bd6fa2ee92559f542fdb26e7c1d", chainparams, StringComparison.Ordinal);
        // Original testnet checkpoint is gone.
        Assert.DoesNotContain("000000002a936ca763904c3c35fce2f3556c559c0214345d31b1bcebf76acb70", chainparams, StringComparison.Ordinal);
        // Original regtest genesis checkpoint is replaced.
        Assert.DoesNotContain("{0, uint256{\"0f9188f13cb7b2c71f2a335e3a4fc328bf5beb436012afca590b1a11466e2206\"}}", chainparams, StringComparison.Ordinal);
    }

    [Fact]
    public void knobs_absent_when_recipe_fields_null_output_is_unchanged()
    {
        // Build a spec with all knob groups explicitly null to prove no-op behaviour.
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec baseSpec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        // Strip any knobs from the sample so this test is always a clean no-op baseline.
        CoinSpec spec = baseSpec with
        {
            Economics = null,
            Difficulty = null,
            Checkpointing = null,
        };

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "kernel", "chainparams.cpp"));

        // Original Bitcoin spacing/timespan values must still be present in main + testnet.
        Assert.Contains("consensus.nPowTargetSpacing = 10 * 60;", chainparams, StringComparison.Ordinal);
        Assert.Contains("consensus.nPowTargetTimespan = 14 * 24 * 60 * 60; // two weeks", chainparams, StringComparison.Ordinal);
        // Regtest: 1-day timespan.
        Assert.Contains("consensus.nPowTargetTimespan = 24 * 60 * 60; // one day", chainparams, StringComparison.Ordinal);

        // validation.cpp: original subsidy literal retained.
        string validation = File.ReadAllText(Path.Combine(_outDir, "src", "validation.cpp"));
        Assert.Contains("CAmount nSubsidy = 50 * COIN;", validation, StringComparison.Ordinal);

        // amount.h: original MAX_MONEY retained.
        string amountH = File.ReadAllText(Path.Combine(_outDir, "src", "consensus", "amount.h"));
        Assert.Contains("static constexpr CAmount MAX_MONEY = 21000000 * COIN;", amountH, StringComparison.Ordinal);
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

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string dir in Directory.GetDirectories(source))
        {
            CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
        }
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
        if (Directory.Exists(_outDir))
        {
            Directory.Delete(_outDir, recursive: true);
        }
    }
}
