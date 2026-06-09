using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Groestlcoin (v29.0) clone. Groestlcoin is Bitcoin Core v29 structure (CMake,
/// <c>src/kernel/chainparams.cpp</c>) but its PoW (<c>CBlock::GetHash()</c>) is Groestl, which
/// cannot be mined in managed C#. So the genesis is <b>compile-and-mine</b>: a self-mining loop is
/// injected into every network's genesis-hash assert so the daemon mines its own Groestl genesis on
/// first start (the same technique the Dash/PIVX generators use via <see cref="Common.GenesisH0"/>),
/// and a <c>genesis-mining.json</c> is written instead of <c>genesis.json</c>.
///
/// <para>
/// The unique challenge here vs. the Dash/PIVX compile-mine models: those are autotools chains whose
/// asserts are the old <c>uint256S("0x...")</c> form, and they rebrand via <c>src/Makefile.am</c>.
/// Groestlcoin is a Bitcoin-v29 CMake tree whose asserts are the new <c>uint256{"..."}</c> form, so
/// <see cref="Common.GenesisH0"/>'s regex does not apply — this generator injects its own v29
/// self-mining loop — and branding is done the CMake way (executable <c>OUTPUT_NAME</c> +
/// <c>src/common/args.cpp</c> conf/datadir names + <c>src/chainparamsbase.cpp</c> RPC ports), like
/// <see cref="BitcoinPowGenerator"/>.
/// </para>
/// </summary>
/// <remarks>
/// Groestlcoin defines FIVE network classes in <c>src/kernel/chainparams.cpp</c>: <c>CMainParams</c>,
/// <c>CTestNetParams</c>, <c>CTestNet4Params</c>, <c>SigNetParams</c>, <c>CRegTestParams</c>. The
/// recipe supplies only the three canonical networks (main/testnet/regtest); testnet4 and signet are
/// not re-identified, but they share the global genesis helper (pszTimestamp + output pubkey), so the
/// self-mining loop is injected into ALL FIVE asserts — those networks then mine their own genesis on
/// the (rare) occasion they are run, so no startup assert can ever fail. Every merkle assert is
/// dropped. The genesis call's <c>nVersion</c> is preserved per network (main 112, others 3); the
/// recipe nTime/nBits/reward are applied and the nNonce slot is zeroed (the loop increments it).
/// </remarks>
public sealed class GroestlcoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/kernel/chainparams.cpp";
    private const string ChainParamsBaseRel = "src/chainparamsbase.cpp";
    private const string CMakeListsRel = "src/CMakeLists.txt";
    private const string ArgsRel = "src/common/args.cpp";

    // Shared genesis-helper literals. pszTimestamp is unique to the helper; the output-pubkey hex
    // appears in BOTH the helper and the testnet4 class (byte-identical), so we replace the unique
    // two-line helper block (pszTimestamp + genesisOutputScript) rather than the pubkey alone.
    private const string OrigHelperBlock =
        "    const char* pszTimestamp = \"Pressure must be put on Vladimir Putin over Crimea\";\n"
        + "    const CScript genesisOutputScript = CScript() << \"04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f\"_hex << OP_CHECKSIG;";

    // The v29 self-mining loop replacing an `assert(consensus.hashGenesisBlock == uint256{"..."});`.
    // References only `genesis`/`consensus`, which exist in every chainparams network scope. The block
    // is groestl-agnostic: it just spins the nonce until the block's own GetHash() meets the compact
    // target (genesis.nBits), prints a GENESISMINE line, and pins the mined hash.
    private const string MiningLoop =
        "{ arith_uint256 bnGenTarget; bool fNeg, fOver; bnGenTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetHash()) > bnGenTarget) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); consensus.hashGenesisBlock = genesis.GetHash(); }";

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Groestlcoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Groestlcoin
            && string.Equals(spec.Algorithm, "groestl", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        var files = new List<GeneratedFile>();

        try
        {
            CopyTree(context.BaseTreePath, context.OutputPath);

            PatchChainParams(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; Groestl genesis self-mining injected (compile-and-mine)"));

            PatchChainParamsBase(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsBaseRel, "RPC ports patched"));

            PatchBranding(spec, context.OutputPath);
            files.Add(new GeneratedFile(CMakeListsRel, "executable output names branded (CMake)"));
            files.Add(new GeneratedFile(ArgsRel, "conf filename + data dirs branded"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (mined by the daemon on the box)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box, so no managed constants are produced.
            var genesis = new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase);
            return new GenerationResult(true, files, [], genesis);
        }
        catch (PatchAnchorException ex)
        {
            return new GenerationResult(
                false, files, [Diagnostic.Error("patch", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void PatchChainParams(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // Genesis helper: rewrite pszTimestamp + genesis output pubkey (one unique two-line block).
        string newHelper =
            $"    const char* pszTimestamp = {CppString(spec.Identity.PszTimestamp)};\n"
            + $"    const CScript genesisOutputScript = CScript() << \"{spec.Identity.GenesisPubKeyHex}\"_hex << OP_CHECKSIG;";
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigHelperBlock, newHelper);

        NetworkSpec main = spec.Networks["main"];
        NetworkSpec testnet = spec.Networks["testnet"];
        NetworkSpec regtest = spec.Networks["regtest"];

        long reward = spec.GenesisRewardSatoshis;

        // Per-network identity. nVersion is preserved (main 112, testnet/regtest 3). The genesis hash
        // assert is converted into a self-mining loop; the merkle assert is dropped (see PatchNetwork).
        c = PatchNetwork(c, "class CMainParams", main, reward,
            origMagic: [0xf9, 0xbe, 0xb4, 0xd4], origPort: 1331,
            origGenesisCall: "genesis = CreateGenesisBlock(1395342829, 220035, 0x1e0fffff, 112, 0);", origVersion: 112,
            origBech32: "grs", origFixedSeeds: "chainparams_seed_main",
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CTestNetParams", testnet, reward,
            origMagic: [0x0b, 0x11, 0x09, 0x07], origPort: 17777,
            origGenesisCall: "genesis = CreateGenesisBlock(1440000002, 6556309, 0x1e00ffff, 3, 0);", origVersion: 3,
            origBech32: "tgrs", origFixedSeeds: "chainparams_seed_test",
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CRegTestParams", regtest, reward,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 18888,
            origGenesisCall: "genesis = CreateGenesisBlock(1440000002, 6556309, 0x1e00ffff, 3, 0);", origVersion: 3,
            origBech32: "grsrt", origFixedSeeds: null,
            spec.Economics, spec.Difficulty);

        // Inject the self-mining loop into EVERY remaining genesis-hash assert (testnet4 + signet,
        // which keep the base identity but share the global helper) and drop every merkle assert, so
        // no network's startup assert can fail. The three recipe networks were already converted in
        // PatchNetwork above; this catches the rest.
        c = InjectRemainingMiningLoops(c);

        // The self-mining loop uses fprintf + arith_uint256; <cstdio> is needed (arith_uint256.h is
        // already included by the base). Add <cstdio> after the first kernel include.
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(
                c,
                "#include <kernel/chainparams.h>",
                "#include <kernel/chainparams.h>\n#include <cstdio>");
        }

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall, int origVersion,
        string origBech32, string? origFixedSeeds,
        EconomicsSpec? economics, DifficultySpec? difficulty)
    {
        // powLimit = target(nBits) so the genesis the daemon mines satisfies the chain's PoW limit.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"consensus\.powLimit\s*=\s*uint256\{""[0-9a-fA-F]+""\};",
            $"consensus.powLimit = uint256{{\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\"}};");

        // Genesis call: apply recipe nTime/nBits/reward, preserve nVersion, zero the nonce (the
        // self-mining loop increments it). The hash/merkle asserts are handled below.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, {origVersion.ToString(CultureInfo.InvariantCulture)}, {reward.ToString(CultureInfo.InvariantCulture)});");

        // Genesis-hash assert -> self-mining loop; merkle assert -> dropped.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"assert\(consensus\.hashGenesisBlock == uint256\{""[0-9a-fA-F]+""\}\);",
            MiningLoop.Replace("$", "$$", StringComparison.Ordinal));
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"assert\(genesis\.hashMerkleRoot == uint256\{""[0-9a-fA-F]+""\}\);",
            "/* merkle assert removed for mining */");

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
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // base58 prefixes. Groestlcoin writes `std::vector<unsigned char>(1,N)` (no space after the
        // comma); SECRET_KEY is alignment-padded before the '=', so the regex tolerates the spacing.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // bech32 HRP.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"bech32_hrp = \"{origBech32}\";", $"bech32_hrp = \"{net.Bech32Hrp}\";");

        // Seed nodes: when configured, drop the base's compiled fixed seeds AND DNS seeds, add the
        // configured ones (so a fresh chain can bootstrap off the build server). regtest has no
        // fixed-seeds anchor, so this only fires on main/testnet.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            var sb = new StringBuilder("vFixedSeeds.clear();\n        vSeeds.clear();");
            foreach (string seed in net.Seeds)
            {
                sb.Append("\n        vSeeds.emplace_back(\"").Append(seed).Append("\");");
            }

            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<uint8_t>(std::begin({origFixedSeeds}), std::end({origFixedSeeds}));",
                sb.ToString());
        }

        // --- Optional economics knobs (applied only when the recipe field is non-null) ---
        if (economics?.BlockTargetSpacingSeconds is { } spacing)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nPowTargetSpacing\s*=\s*[^;]+;",
                $"consensus.nPowTargetSpacing = {spacing.ToString(CultureInfo.InvariantCulture)};");
        }

        if (economics?.SubsidyHalvingIntervalBlocks is { } halvingInterval)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nSubsidyHalvingInterval\s*=\s*\d+;",
                $"consensus.nSubsidyHalvingInterval = {halvingInterval.ToString(CultureInfo.InvariantCulture)};");
        }

        // --- Optional difficulty knobs ---
        if (difficulty?.PowTargetTimespanSeconds is { } timespan)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nPowTargetTimespan\s*=\s*[^;]+;",
                $"consensus.nPowTargetTimespan = {timespan.ToString(CultureInfo.InvariantCulture)};");
        }

        if (difficulty?.AllowMinDifficultyBlocks is { } allowMin)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.fPowAllowMinDifficultyBlocks\s*=\s*(?:true|false);",
                $"consensus.fPowAllowMinDifficultyBlocks = {(allowMin ? "true" : "false")};");
        }

        if (difficulty?.NoRetargeting is { } noRetarget)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.fPowNoRetargeting\s*=\s*(?:true|false);",
                $"consensus.fPowNoRetargeting = {(noRetarget ? "true" : "false")};");
        }

        return c;
    }

    /// <summary>
    /// Converts every <i>remaining</i> <c>assert(consensus.hashGenesisBlock == uint256{"..."});</c>
    /// (testnet4 + signet, which were not handled per-network) into the self-mining loop, and drops
    /// every remaining merkle assert. After PatchNetwork has consumed the three recipe networks, this
    /// is a whole-file sweep so no startup assert can fail on any chain.
    /// </summary>
    private static string InjectRemainingMiningLoops(string c)
    {
        var hashAssert = new System.Text.RegularExpressions.Regex(
            @"assert\(consensus\.hashGenesisBlock == uint256\{""[0-9a-fA-F]+""\}\);",
            System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5));
        var merkleAssert = new System.Text.RegularExpressions.Regex(
            @"assert\(genesis\.hashMerkleRoot == uint256\{""[0-9a-fA-F]+""\}\);",
            System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5));

        c = hashAssert.Replace(c, _ => MiningLoop);
        c = merkleAssert.Replace(c, _ => "/* merkle assert removed for mining */");
        return c;
    }

    private static void PatchChainParamsBase(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsBaseRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        c = PatchSetEngine.ReplaceGlobalOnce(c, "(\"\", 1441)", $"(\"\", {spec.Networks["main"].RpcPort})");
        c = PatchSetEngine.ReplaceGlobalOnce(c, "(\"testnet3\", 17766)", $"(\"testnet3\", {spec.Networks["testnet"].RpcPort})");
        c = PatchSetEngine.ReplaceGlobalOnce(c, "(\"regtest\", 18443)", $"(\"regtest\", {spec.Networks["regtest"].RpcPort})");

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// CMake-way branding: append <c>OUTPUT_NAME</c> overrides for the daemon/cli/tx/util/wallet/gui
    /// targets to <c>src/CMakeLists.txt</c> (each guarded by <c>if(TARGET)</c> so it applies only to
    /// what is built), and rebrand the conf filename + data-directory names in
    /// <c>src/common/args.cpp</c>. Groestlcoin's CMake targets are already named <c>groestlcoind</c>
    /// etc., so <c>--target groestlcoind</c> still works; only <c>OUTPUT_NAME</c> changes.
    /// </summary>
    private static void PatchBranding(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();

        string cmakePath = Path.Combine(outRoot, CMakeListsRel.Replace('/', Path.DirectorySeparatorChar));
        string cmake = File.ReadAllText(cmakePath);
        var renames = new (string Target, string Output)[]
        {
            ("groestlcoind", $"{b.BinaryName}d"),
            ("groestlcoin-cli", $"{b.BinaryName}-cli"),
            ("groestlcoin-qt", $"{b.BinaryName}-qt"),
            ("groestlcoin-tx", $"{b.BinaryName}-tx"),
            ("groestlcoin-util", $"{b.BinaryName}-util"),
            ("groestlcoin-wallet", $"{b.BinaryName}-wallet"),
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

        // Conf filename + data directory names: src/common/args.cpp.
        string argsPath = Path.Combine(outRoot, ArgsRel.Replace('/', Path.DirectorySeparatorChar));
        string args = File.ReadAllText(argsPath);

        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "const char * const BITCOIN_CONF_FILENAME = \"groestlcoin.conf\";",
            $"const char * const BITCOIN_CONF_FILENAME = \"{b.ConfFileName}\";");

        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    fs::path legacy_path = GetSpecialFolderPath(CSIDL_APPDATA) / \"Groestlcoin\";",
            $"    fs::path legacy_path = GetSpecialFolderPath(CSIDL_APPDATA) / \"{b.DataDirOther}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    return GetSpecialFolderPath(CSIDL_LOCAL_APPDATA) / \"Groestlcoin\";",
            $"    return GetSpecialFolderPath(CSIDL_LOCAL_APPDATA) / \"{b.DataDirOther}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    return pathRet / \"Library/Application Support/Groestlcoin\";",
            $"    return pathRet / \"Library/Application Support/{b.DataDirOther}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    return pathRet / \".groestlcoin\";",
            $"    return pathRet / \".{b.BinaryName}\";");

        File.WriteAllText(argsPath, args);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "groestl",
            ["note"] = "Genesis is mined by the daemon on first start (compile-and-mine self-mining loop). "
                + "Read the GENESISMINE line from stderr and pin the printed hash for production checkpoints.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "groestl",
            };
        }

        root["networks"] = networks;
        string json = root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outRoot, "genesis-mining.json"), json + Environment.NewLine);
    }

    private static void WriteCoinMd(CoinSpec spec, string outRoot)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(spec.Identity.Name).Append(" (").Append(spec.Identity.Ticker).AppendLine(")");
        sb.AppendLine();
        sb.Append("Generated by CoinCreators from Groestlcoin ").Append(spec.BaseVersion)
            .Append(" — Proof of Work, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (Groestl `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Groestlcoin is a Bitcoin Core v29 CMake tree with FIVE networks");
        sb.AppendLine("(main/testnet/testnet4/signet/regtest); only main/testnet/regtest are re-identified.");
        sb.AppendLine();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            sb.Append("## ").AppendLine(network);
            sb.Append("- nTime: ").Append(net.NTime.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- nBits: ").AppendLine(net.NBits);
            sb.Append("- magic: ").Append(net.MagicBytes)
                .Append(", p2p port: ").Append(net.P2pPort.ToString(CultureInfo.InvariantCulture))
                .Append(", rpc port: ").Append(net.RpcPort.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- base58 prefixes: pubkey ").Append(net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture))
                .Append(", script ").Append(net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture))
                .Append(", secret ").Append(net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- bech32 HRP: ").AppendLine(net.Bech32Hrp);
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
