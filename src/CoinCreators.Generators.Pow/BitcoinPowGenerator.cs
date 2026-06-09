using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Bitcoin (v29.1) SHA-256d clone: copies the base tree, mines a fresh genesis for
/// each classic network (main / testnet3 / regtest), and rewrites the chain-identity values in
/// <c>chainparams.cpp</c> and <c>chainparamsbase.cpp</c> so the daemon builds and accepts its own
/// genesis. testnet4 and signet are left untouched (they still compile; just unused).
/// Optionally applies economics/difficulty/checkpointing/rewards recipe knobs when non-null.
/// </summary>
public sealed partial class BitcoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/kernel/chainparams.cpp";
    private const string ChainParamsBaseRel = "src/chainparamsbase.cpp";
    private const string CMakeListsRel = "src/CMakeLists.txt";
    private const string ArgsRel = "src/common/args.cpp";
    private const string ValidationRel = "src/validation.cpp";
    private const string AmountHRel = "src/consensus/amount.h";

    // Shared genesis-helper literals (the 2-arg CreateGenesisBlock; one global edit each).
    private const string OrigPszTimestamp =
        "\"The Times 03/Jan/2009 Chancellor on brink of second bailout for banks\"";
    private const string OrigGenesisPubKey =
        "\"04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f\"";

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Bitcoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Bitcoin
            && string.Equals(spec.Algorithm, "sha256d", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        var files = new List<GeneratedFile>();

        try
        {
            CopyTree(context.BaseTreePath, context.OutputPath);

            // Mine a fresh genesis per network.
            var genesis = new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase);
            foreach (string network in CoinSpec.NetworkOrder)
            {
                NetworkSpec net = spec.Networks[network];
                var parameters = new GenesisParameters(
                    TimestampMessage: spec.Identity.PszTimestamp,
                    OutputPubKey: Convert.FromHexString(spec.Identity.GenesisPubKeyHex),
                    RewardSatoshis: spec.GenesisRewardSatoshis,
                    Time: net.NTime,
                    Bits: net.ParseNBits(),
                    Version: 1);
                genesis[network] = GenesisMiner.Mine(parameters, context.Algorithm);
            }

            PatchChainParams(spec, genesis, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + genesis patched"));

            PatchChainParamsBase(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsBaseRel, "RPC ports patched"));

            PatchBranding(spec, context.OutputPath);
            files.Add(new GeneratedFile(CMakeListsRel, "executable names branded"));
            files.Add(new GeneratedFile(ArgsRel, "conf filename + data dirs branded"));

            DeepRebrand(spec, context.OutputPath, files);

            if (PatchEconomicsKnobs(spec, context.OutputPath))
            {
                files.Add(new GeneratedFile(ValidationRel, "GetBlockSubsidy patched"));
                files.Add(new GeneratedFile(AmountHRel, "MAX_MONEY patched"));
            }

            WriteGenesisJson(genesis, spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis.json", "mined genesis constants"));

            WriteCoinMd(spec, genesis, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            return new GenerationResult(true, files, [], genesis);
        }
        catch (PatchAnchorException ex)
        {
            return new GenerationResult(
                false, files, [Diagnostic.Error("patch", ex.Message)],
                new Dictionary<string, GenesisConstants>());
        }
    }

    private static void PatchChainParams(
        CoinSpec spec, Dictionary<string, GenesisConstants> genesis, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // Two global edits to the shared genesis helper.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisPubKey, CppString(spec.Identity.GenesisPubKeyHex));

        long reward = spec.GenesisRewardSatoshis;

        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], genesis["main"], reward,
            origPowLimit: "00000000ffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
            origMagic: [0xf9, 0xbe, 0xb4, 0xd9], origPort: 8333,
            origGenesisCall: "genesis = CreateGenesisBlock(1231006505, 2083236893, 0x1d00ffff, 1, 50 * COIN);",
            origHash: "000000000019d6689c085ae165831e934ff763ae46a2a6c172b3f1b60a8ce26f",
            origMerkle: "4a5e1e4baab89f3a32518a88c31bc87f618f76673e2cc77ab2127b7afdeda33b",
            origBech32: "bc", origFixedSeeds: "chainparams_seed_main",
            origHalvingInterval: 210000,
            origTargetTimespan: "14 * 24 * 60 * 60; // two weeks",
            origTargetSpacing: "10 * 60",
            origAllowMinDifficulty: "false",
            origNoRetargeting: "false",
            origCheckpointData: BuildOrigMainCheckpoint(),
            spec.Economics, spec.Difficulty, spec.Checkpointing);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], genesis["testnet"], reward,
            origPowLimit: "00000000ffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
            origMagic: [0x0b, 0x11, 0x09, 0x07], origPort: 18333,
            origGenesisCall: "genesis = CreateGenesisBlock(1296688602, 414098458, 0x1d00ffff, 1, 50 * COIN);",
            origHash: "000000000933ea01ad0ee984209779baaec3ced90fa3f408719526f8d77f4943",
            origMerkle: "4a5e1e4baab89f3a32518a88c31bc87f618f76673e2cc77ab2127b7afdeda33b",
            origBech32: "tb", origFixedSeeds: "chainparams_seed_test",
            origHalvingInterval: 210000,
            origTargetTimespan: "14 * 24 * 60 * 60; // two weeks",
            origTargetSpacing: "10 * 60",
            origAllowMinDifficulty: "true",
            origNoRetargeting: "false",
            origCheckpointData: BuildOrigTestnetCheckpoint(),
            spec.Economics, spec.Difficulty, spec.Checkpointing);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], genesis["regtest"], reward,
            origPowLimit: "7fffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 18444,
            origGenesisCall: "genesis = CreateGenesisBlock(1296688602, 2, 0x207fffff, 1, 50 * COIN);",
            origHash: "0f9188f13cb7b2c71f2a335e3a4fc328bf5beb436012afca590b1a11466e2206",
            origMerkle: "4a5e1e4baab89f3a32518a88c31bc87f618f76673e2cc77ab2127b7afdeda33b",
            origBech32: "bcrt", origFixedSeeds: null,
            origHalvingInterval: 150,
            origTargetTimespan: "24 * 60 * 60; // one day",
            origTargetSpacing: "10 * 60",
            origAllowMinDifficulty: "true",
            origNoRetargeting: "true",
            origCheckpointData: BuildOrigRegTestCheckpoint(),
            spec.Economics, spec.Difficulty, spec.Checkpointing);

        c = PatchSignetAsserts(c, spec);

        File.WriteAllText(path, c);
    }

    // ---- Checkpoint block strings for each network ----

    private static string BuildOrigMainCheckpoint() =>
        """
                checkpointData = {
                    {
                        { 11111, uint256{"0000000069e244f73d78e8fd29ba2fd2ed618bd6fa2ee92559f542fdb26e7c1d"}},
                        { 33333, uint256{"000000002dd5588a74784eaa7ab0507a18ad16a236e7b1ce69f00d7ddfb5d0a6"}},
                        { 74000, uint256{"0000000000573993a3c9e41ce34471c079dcf5f52a0e824a81e7f953b8661a20"}},
                        {105000, uint256{"00000000000291ce28027faea320c8d2b054b2e0fe44a773f3eefb151d6bdc97"}},
                        {134444, uint256{"00000000000005b12ffd4cd315cd34ffd4a594f430ac814c91184a0d42d2b0fe"}},
                        {168000, uint256{"000000000000099e61ea72015e79632f216fe6cb33d7899acb35b75c8303b763"}},
                        {193000, uint256{"000000000000059f452a5f7340de6682a977387c17010ff6e6c3bd83ca8b1317"}},
                        {210000, uint256{"000000000000048b95347e83192f69cf0366076336c639f9b7228e9ba171342e"}},
                        {216116, uint256{"00000000000001b4f4b433e81ee46494af945cf96014816a4e2370f11b23df4e"}},
                        {225430, uint256{"00000000000001c108384350f74090433e7fcf79a606b8e797f065b130575932"}},
                        {250000, uint256{"000000000000003887df1f29024b06fc2200b55f8af8f35453d7be294df2d214"}},
                        {279000, uint256{"0000000000000001ae8c72a0b0c301f67e3afca10e819efa9041e458e9bd7e40"}},
                        {295000, uint256{"00000000000000004d9b4ef50f0f9d686fd69db2e03af35a100370c64632a983"}},
                    }
                };
        """;

    private static string BuildOrigTestnetCheckpoint() =>
        """
                checkpointData = {
                    {
                        {546, uint256{"000000002a936ca763904c3c35fce2f3556c559c0214345d31b1bcebf76acb70"}},
                    }
                };
        """;

    private static string BuildOrigRegTestCheckpoint() =>
        """
                checkpointData = {
                    {
                        {0, uint256{"0f9188f13cb7b2c71f2a335e3a4fc328bf5beb436012afca590b1a11466e2206"}},
                    }
                };
        """;

    /// <summary>
    /// Signet also uses the shared 5-arg <c>CreateGenesisBlock</c>, so the global pszTimestamp/pubkey
    /// edits changed its genesis too. We don't run signet, but its constructor asserts the genesis hash
    /// at daemon startup, so the asserts must stay consistent. Recompute at signet's fixed v29.1 params
    /// (no mining — signet's PoW is never validated because the chain isn't run). testnet4 is untouched
    /// (it uses its own coinbase message).
    /// </summary>
    private static string PatchSignetAsserts(string c, CoinSpec spec)
    {
        var p = new GenesisParameters(
            TimestampMessage: spec.Identity.PszTimestamp,
            OutputPubKey: Convert.FromHexString(spec.Identity.GenesisPubKeyHex),
            RewardSatoshis: 5_000_000_000L, // signet keeps its original `50 * COIN`
            Time: 1598918400u,
            Bits: 0x1e0377aeu,
            Version: 1);
        GenesisConstants g = GenesisBuilder.Compute(p, 52613770u);

        c = PatchSetEngine.ReplaceInRegion(c, "class SigNetParams",
            "assert(consensus.hashGenesisBlock == uint256{\"00000008819873e925422c1ff0f99f7cc9bbb232af63a077a480a3633bee1ef6\"});",
            $"assert(consensus.hashGenesisBlock == uint256{{\"{g.BlockHashHex}\"}});");
        c = PatchSetEngine.ReplaceInRegion(c, "class SigNetParams",
            "assert(genesis.hashMerkleRoot == uint256{\"4a5e1e4baab89f3a32518a88c31bc87f618f76673e2cc77ab2127b7afdeda33b\"});",
            $"assert(genesis.hashMerkleRoot == uint256{{\"{g.MerkleRootHex}\"}});");
        return c;
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, GenesisConstants g, long reward,
        string origPowLimit, byte[] origMagic, int origPort,
        string origGenesisCall, string origHash, string origMerkle,
        string origBech32, string? origFixedSeeds,
        int origHalvingInterval, string origTargetTimespan, string origTargetSpacing,
        string origAllowMinDifficulty, string origNoRetargeting,
        string origCheckpointData,
        EconomicsSpec? economics, DifficultySpec? difficulty, CheckpointingSpec? checkpointing)
    {
        // powLimit = target(nBits), uniformly.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"consensus.powLimit = uint256{{\"{origPowLimit}\"}};",
            $"consensus.powLimit = uint256{{\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\"}};");

        // Magic bytes.
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]:x2};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        // P2P port.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort};", $"nDefaultPort = {net.P2pPort};");

        // Genesis call + asserts.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime}, {g.Nonce}, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"assert(consensus.hashGenesisBlock == uint256{{\"{origHash}\"}});",
            $"assert(consensus.hashGenesisBlock == uint256{{\"{g.BlockHashHex}\"}});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"assert(genesis.hashMerkleRoot == uint256{{\"{origMerkle}\"}});",
            $"assert(genesis.hashMerkleRoot == uint256{{\"{g.MerkleRootHex}\"}});");

        // base58 prefixes (regex tolerates the alignment spacing on SECRET_KEY).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix});");

        // bech32 HRP.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"bech32_hrp = \"{origBech32}\";", $"bech32_hrp = \"{net.Bech32Hrp}\";");

        // Seed nodes. Always drop the base chain's compiled-in fixed seeds (Bitcoin IPs). When the
        // recipe configures seedNodes for this network, also drop the base's DNS seeds (vSeeds) and
        // add the configured ones — Bitcoin resolves each vSeeds entry through the system resolver,
        // so a literal IP (e.g. the build server) resolves to itself and works as a seed. With no
        // configured seeds the base's DNS seeds are left untouched (unchanged behaviour). regtest
        // has no fixed-seeds line, so this anchor only fires on main/testnet.
        if (origFixedSeeds is not null)
        {
            string replacement = "vFixedSeeds.clear();";
            if (net.Seeds.Count > 0)
            {
                var sb = new StringBuilder("vFixedSeeds.clear();\n        vSeeds.clear();");
                foreach (string seed in net.Seeds)
                {
                    sb.Append("\n        vSeeds.emplace_back(\"").Append(seed).Append("\");");
                }

                replacement = sb.ToString();
            }

            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<uint8_t>(std::begin({origFixedSeeds}), std::end({origFixedSeeds}));",
                replacement);
        }

        // ---- Optional recipe knobs (applied only when non-null) ----

        // economics.subsidyHalvingIntervalBlocks -> consensus.nSubsidyHalvingInterval
        if (economics?.SubsidyHalvingIntervalBlocks is { } halvingInterval)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.nSubsidyHalvingInterval = {origHalvingInterval};",
                $"consensus.nSubsidyHalvingInterval = {halvingInterval};");
        }

        // economics.blockTargetSpacingSeconds -> consensus.nPowTargetSpacing
        if (economics?.BlockTargetSpacingSeconds is { } spacing)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.nPowTargetSpacing = {origTargetSpacing};",
                $"consensus.nPowTargetSpacing = {spacing};");
        }

        // difficulty.powTargetTimespanSeconds -> consensus.nPowTargetTimespan
        if (difficulty?.PowTargetTimespanSeconds is { } timespan)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.nPowTargetTimespan = {origTargetTimespan}",
                $"consensus.nPowTargetTimespan = {timespan};");
        }

        // difficulty.allowMinDifficultyBlocks -> consensus.fPowAllowMinDifficultyBlocks
        if (difficulty?.AllowMinDifficultyBlocks is { } allowMin)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.fPowAllowMinDifficultyBlocks = {origAllowMinDifficulty};",
                $"consensus.fPowAllowMinDifficultyBlocks = {(allowMin ? "true" : "false")};");
        }

        // difficulty.noRetargeting -> consensus.fPowNoRetargeting
        if (difficulty?.NoRetargeting is { } noRetarget)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.fPowNoRetargeting = {origNoRetargeting};",
                $"consensus.fPowNoRetargeting = {(noRetarget ? "true" : "false")};");
        }

        // checkpointing.static -> replace the checkpointData block
        if (checkpointing?.Static is { Count: > 0 } staticCheckpoints)
        {
            string newCheckpointData = BuildCheckpointDataBlock(staticCheckpoints);
            c = PatchSetEngine.ReplaceInRegion(c, region, origCheckpointData, newCheckpointData);
        }

        return c;
    }

    /// <summary>
    /// Builds a C++ <c>checkpointData = { { ... } };</c> block from a list of static checkpoints.
    /// </summary>
    private static string BuildCheckpointDataBlock(IReadOnlyList<CheckpointSpec> checkpoints)
    {
        var sb = new StringBuilder();
        sb.AppendLine("        checkpointData = {");
        sb.AppendLine("            {");
        foreach (CheckpointSpec cp in checkpoints)
        {
            sb.Append("                {").Append(cp.Height)
              .Append(", uint256{\"").Append(cp.Hash).AppendLine("\"}},");
        }

        sb.AppendLine("            }");
        sb.Append("        };");
        return sb.ToString();
    }

    /// <summary>
    /// Patches <c>src/validation.cpp</c> (InitialBlockRewardSatoshis) and
    /// <c>src/consensus/amount.h</c> (MaxMoneySatoshis). Only called when at least one of the
    /// two fields is set. Returns <c>true</c> if any patch was applied.
    /// </summary>
    private static bool PatchEconomicsKnobs(CoinSpec spec, string outRoot)
    {
        bool anyPatched = false;

        // InitialBlockRewardSatoshis -> GetBlockSubsidy's CAmount nSubsidy = 50 * COIN;
        if (spec.Economics?.InitialBlockRewardSatoshis is { } rewardSats)
        {
            string validationPath = Path.Combine(outRoot, ValidationRel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(validationPath))
            {
                string vc = File.ReadAllText(validationPath);
                vc = PatchSetEngine.ReplaceGlobalOnce(vc,
                    "    CAmount nSubsidy = 50 * COIN;",
                    $"    CAmount nSubsidy = {rewardSats.ToString(CultureInfo.InvariantCulture)};");
                File.WriteAllText(validationPath, vc);
                anyPatched = true;
            }
        }

        // MaxMoneySatoshis -> amount.h MAX_MONEY
        if (spec.Economics?.MaxMoneySatoshis is { } maxMoney)
        {
            string amountPath = Path.Combine(outRoot, AmountHRel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(amountPath))
            {
                string ac = File.ReadAllText(amountPath);
                ac = PatchSetEngine.ReplaceGlobalOnce(ac,
                    "static constexpr CAmount MAX_MONEY = 21000000 * COIN;",
                    $"static constexpr CAmount MAX_MONEY = {maxMoney.ToString(CultureInfo.InvariantCulture)};");
                File.WriteAllText(amountPath, ac);
                anyPatched = true;
            }
        }

        return anyPatched;
    }

    private static void PatchChainParamsBase(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsBaseRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        c = PatchSetEngine.ReplaceGlobalOnce(c, "(\"\", 8332)", $"(\"\", {spec.Networks["main"].RpcPort})");
        c = PatchSetEngine.ReplaceGlobalOnce(c, "(\"testnet3\", 18332)", $"(\"testnet3\", {spec.Networks["testnet"].RpcPort})");
        c = PatchSetEngine.ReplaceGlobalOnce(c, "(\"regtest\", 18443)", $"(\"regtest\", {spec.Networks["regtest"].RpcPort})");

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Renames the daemon/cli executables and the conf file + data directory names to the coin's
    /// branding. CMake target names stay <c>bitcoind</c>/<c>bitcoin-cli</c> (so existing build
    /// invocations keep working); only the output filename and the runtime filesystem names change.
    /// </summary>
    private static void PatchBranding(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();

        // 1. Executable output names: append a CMake block to src/CMakeLists.txt. Every Bitcoin
        //    executable (daemon, cli, GUI, and the tx/util/wallet tools) is rebranded; each is
        //    guarded by if(TARGET) so it applies only to whatever was actually built. CMake target
        //    names stay bitcoin* (so `--target bitcoind` etc. keep working); only OUTPUT_NAME changes.
        string cmakePath = Path.Combine(outRoot, CMakeListsRel.Replace('/', Path.DirectorySeparatorChar));
        string cmake = File.ReadAllText(cmakePath);
        var renames = new (string Target, string Output)[]
        {
            ("bitcoind", $"{b.BinaryName}d"),
            ("bitcoin-cli", $"{b.BinaryName}-cli"),
            ("bitcoin-qt", $"{b.BinaryName}-qt"),
            ("bitcoin-tx", $"{b.BinaryName}-tx"),
            ("bitcoin-util", $"{b.BinaryName}-util"),
            ("bitcoin-wallet", $"{b.BinaryName}-wallet"),
        };
        var sb = new StringBuilder("\n# ---- CoinCreators branding: rename executables ----\n");
        foreach ((string target, string output) in renames)
        {
            sb.Append("if(TARGET ").Append(target).Append(")\n")
              .Append("  set_target_properties(").Append(target)
              .Append(" PROPERTIES OUTPUT_NAME \"").Append(output).Append("\")\n")
              .Append("endif()\n");
        }

        File.WriteAllText(cmakePath, cmake + sb);

        // 2 + 3. Conf filename and data directory names: src/common/args.cpp.
        string argsPath = Path.Combine(outRoot, ArgsRel.Replace('/', Path.DirectorySeparatorChar));
        string args = File.ReadAllText(argsPath);

        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "const char * const BITCOIN_CONF_FILENAME = \"bitcoin.conf\";",
            $"const char * const BITCOIN_CONF_FILENAME = \"{b.ConfFileName}\";");

        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    fs::path legacy_path = GetSpecialFolderPath(CSIDL_APPDATA) / \"Bitcoin\";",
            $"    fs::path legacy_path = GetSpecialFolderPath(CSIDL_APPDATA) / \"{b.DataDirOther}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    return GetSpecialFolderPath(CSIDL_LOCAL_APPDATA) / \"Bitcoin\";",
            $"    return GetSpecialFolderPath(CSIDL_LOCAL_APPDATA) / \"{b.DataDirOther}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    return pathRet / \"Library/Application Support/Bitcoin\";",
            $"    return pathRet / \"Library/Application Support/{b.DataDirOther}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    return pathRet / \".bitcoin\";",
            $"    return pathRet / \".{b.BinaryName}\";");

        File.WriteAllText(argsPath, args);
    }

    private static void WriteGenesisJson(
        Dictionary<string, GenesisConstants> genesis, CoinSpec spec, string outRoot)
    {
        var root = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            GenesisConstants g = genesis[network];
            root[network] = new JsonObject
            {
                ["hash"] = g.BlockHashHex,
                ["merkle"] = g.MerkleRootHex,
                ["nonce"] = g.Nonce,
                ["bits"] = spec.Networks[network].NBits,
            };
        }

        string json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outRoot, "genesis.json"), json + Environment.NewLine);
    }

    private static void WriteCoinMd(
        CoinSpec spec, Dictionary<string, GenesisConstants> genesis, string outRoot)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(spec.Identity.Name).Append(" (").Append(spec.Identity.Ticker).AppendLine(")");
        sb.AppendLine();
        sb.Append("Generated by CoinCreators from Bitcoin ").Append(spec.BaseVersion)
            .Append(" — algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            GenesisConstants g = genesis[network];
            NetworkSpec net = spec.Networks[network];
            sb.Append("## ").AppendLine(network);
            sb.Append("- genesis hash: `").Append(g.BlockHashHex).AppendLine("`");
            sb.Append("- merkle root: `").Append(g.MerkleRootHex).AppendLine("`");
            sb.Append("- nonce: ").Append(g.Nonce.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- nBits: ").AppendLine(net.NBits);
            sb.Append("- magic: ").Append(net.MagicBytes)
                .Append(", p2p port: ").Append(net.P2pPort.ToString(CultureInfo.InvariantCulture))
                .Append(", rpc port: ").Append(net.RpcPort.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.AppendLine();
        }

        File.WriteAllText(Path.Combine(outRoot, "COIN.md"), sb.ToString());
    }

    private static void CopyTree(string source, string destination)
    {
        var src = new DirectoryInfo(source);
        if (!src.Exists)
        {
            throw new DirectoryNotFoundException($"base tree not found: {source}");
        }

        Directory.CreateDirectory(destination);
        foreach (FileInfo file in src.GetFiles())
        {
            file.CopyTo(Path.Combine(destination, file.Name), overwrite: true);
        }

        foreach (DirectoryInfo dir in src.GetDirectories())
        {
            if (string.Equals(dir.Name, ".git", StringComparison.Ordinal))
            {
                continue;
            }

            CopyTree(dir.FullName, Path.Combine(destination, dir.Name));
        }
    }

    private static string CppString(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (char ch in value)
        {
            if (ch is '\\' or '"')
            {
                sb.Append('\\');
            }

            sb.Append(ch);
        }

        return sb.Append('"').ToString();
    }
}
