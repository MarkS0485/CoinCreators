using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Namecoin (nc29.1) SHA-256d clone. Namecoin is Bitcoin Core 29.1 plus the
/// name/value (.bit) registration layer and AuxPoW merged mining, so its genesis is SHA-256d and
/// is <b>managed-mined</b> in C# exactly like the Bitcoin base — the name layer and AuxPoW are
/// inherited by the generated coin for free and need no genesis work.
///
/// Two quirks versus the Bitcoin base, both handled here:
/// 1. Namecoin has two genesis helpers: <c>CreateGenesisBlock(nTime,...)</c> (main) and
///    <c>CreateTestnetGenesisBlock(...)</c> (testnet/testnet4/signet/regtest). The main helper uses
///    a non-standard coinbase scriptSig (<c>0x1c007fff &lt;&lt; CScriptNum(522)</c>) and Namecoin's own
///    output pubkey, while the testnet helper uses the canonical Bitcoin form. For a generated coin
///    we standardise the main helper to the canonical <c>0x1d00ffff &lt;&lt; CScriptNum(4)</c> form and
///    brand both helpers to the coin's pszTimestamp + pubkey, so every network's coinbase matches
///    what <see cref="GenesisMiner"/> builds (lead value 486604799, second push 4).
/// 2. The CMake targets are already named <c>namecoind</c>/<c>namecoin-cli</c>/... and
///    <c>args.cpp</c> is pre-branded to <c>namecoin.conf</c>/<c>Namecoin</c>/<c>.namecoin</c>, so the
///    branding patch rewrites those (not Bitcoin's) strings.
///
/// main/testnet/regtest are mined from the recipe; testnet4 and signet are never run but still
/// assert their genesis at construction, so their asserts are recomputed for the branded coinbase.
/// </summary>
public sealed class NamecoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/kernel/chainparams.cpp";
    private const string ChainParamsBaseRel = "src/chainparamsbase.cpp";
    private const string CMakeListsRel = "src/CMakeLists.txt";
    private const string ArgsRel = "src/common/args.cpp";

    // ---- genesis-helper branding (the two wrapper bodies) ----
    private const string MainOrigPszTimestamp =
        "\"... choose what comes next.  Lives of your own, or a return to chains. -- V\"";
    private const string TestOrigPszTimestamp =
        "\"The Times 03/Jan/2009 Chancellor on brink of second bailout for banks\"";
    private const string MainOrigScriptSigLead = "0x1c007fff << CScriptNum(522)";
    private const string StandardScriptSigLead = "0x1d00ffff << CScriptNum(4)";
    private const string MainOrigOutputPubKey =
        "ParseHex(\"04b620369050cd899ffbbc4e8ee51e8c4534a855bb463439d63d235d4779685d8b6f4870a238cf365ac94fa13ef9a2a22cd99d0d5ee86dcabcafce36c7acf43ce5\")";
    private const string TestOrigOutputPubKey =
        "\"04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f\"_hex_v_u8";

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Namecoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Namecoin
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + genesis patched (managed-mined)"));

            PatchChainParamsBase(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsBaseRel, "RPC ports patched"));

            PatchBranding(spec, context.OutputPath);
            files.Add(new GeneratedFile(CMakeListsRel, "executable names branded"));
            files.Add(new GeneratedFile(ArgsRel, "conf filename + data dirs branded"));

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

        // --- brand + standardise the two genesis helpers so all networks share the coin's coinbase
        //     in the canonical form GenesisMiner builds (lead 0x1d00ffff, second push 4) ---
        c = PatchSetEngine.ReplaceGlobalOnce(c, MainOrigScriptSigLead, StandardScriptSigLead);
        c = PatchSetEngine.ReplaceGlobalOnce(c, MainOrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, TestOrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, MainOrigOutputPubKey,
            $"ParseHex({CppString(spec.Identity.GenesisPubKeyHex)})");
        c = PatchSetEngine.ReplaceGlobalOnce(c, TestOrigOutputPubKey,
            $"{CppString(spec.Identity.GenesisPubKeyHex)}_hex_v_u8");

        long reward = spec.GenesisRewardSatoshis;

        // main — uses CreateGenesisBlock(...)
        c = PatchNetwork(c, "class CMainParams", "CreateGenesisBlock",
            spec.Networks["main"], genesis["main"], reward,
            origPowLimit: "00000000ffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
            origMagic: [0xf9, 0xbe, 0xb4, 0xfe], origPort: 8334,
            origGenesisArgs: "1303000001, 0xa21ea192u, 0x1c007fff, 1, 50 * COIN",
            origHash: "000000000062b72c5e2ceb45fbc8587e807c155b0da735e6483dfba2f0a9c770",
            origMerkle: "41c62dbd9068c89a449525e3cd5ac61b20ece28c3c38b3f35b2161f0e6d3cb0d",
            origBech32: "nc", origFixedSeeds: "chainparams_seed_main");

        // testnet — uses CreateTestnetGenesisBlock(...)
        c = PatchNetwork(c, "class CTestNetParams", "CreateTestnetGenesisBlock",
            spec.Networks["testnet"], genesis["testnet"], reward,
            origPowLimit: "0000000fffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
            origMagic: [0xfa, 0xbf, 0xb5, 0xfe], origPort: 18334,
            origGenesisArgs: "1296688602, 0x16ec0bff, 0x1d07fff8, 1, 50 * COIN",
            origHash: "00000007199508e34a9ff81e6ec0c477a4cccff2a4767a8eee39c11db367b008",
            origMerkle: "4a5e1e4baab89f3a32518a88c31bc87f618f76673e2cc77ab2127b7afdeda33b",
            origBech32: "tn", origFixedSeeds: null);

        // regtest — uses CreateTestnetGenesisBlock(...)
        c = PatchNetwork(c, "class CRegTestParams", "CreateTestnetGenesisBlock",
            spec.Networks["regtest"], genesis["regtest"], reward,
            origPowLimit: "7fffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 18444,
            origGenesisArgs: "1296688602, 2, 0x207fffff, 1, 50 * COIN",
            origHash: "0f9188f13cb7b2c71f2a335e3a4fc328bf5beb436012afca590b1a11466e2206",
            origMerkle: "4a5e1e4baab89f3a32518a88c31bc87f618f76673e2cc77ab2127b7afdeda33b",
            origBech32: "ncrt", origFixedSeeds: null);

        // testnet4 + signet are never run but assert their genesis at construction; the branded
        // coinbase changed their merkle/hash, so recompute the asserts (no mining — not validated).
        c = RecomputeUnminedAsserts(c, "class CTestNet4Params", spec,
            time: 1296688602u, bits: 0x1d07fff8u, nonce: 0x16ec0bffu,
            origHash: "00000007199508e34a9ff81e6ec0c477a4cccff2a4767a8eee39c11db367b008",
            origMerkle: "4a5e1e4baab89f3a32518a88c31bc87f618f76673e2cc77ab2127b7afdeda33b");
        c = RecomputeUnminedAsserts(c, "class SigNetParams", spec,
            time: 1598918400u, bits: 0x1e0377aeu, nonce: 52613770u,
            origHash: "00000008819873e925422c1ff0f99f7cc9bbb232af63a077a480a3633bee1ef6",
            origMerkle: "4a5e1e4baab89f3a32518a88c31bc87f618f76673e2cc77ab2127b7afdeda33b");

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, string genesisFunc, NetworkSpec net, GenesisConstants g, long reward,
        string origPowLimit, byte[] origMagic, int origPort,
        string origGenesisArgs, string origHash, string origMerkle,
        string origBech32, string? origFixedSeeds)
    {
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"consensus.powLimit = uint256{{\"{origPowLimit}\"}};",
            $"consensus.powLimit = uint256{{\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\"}};");

        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]:x2};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort};", $"nDefaultPort = {net.P2pPort};");

        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"genesis = {genesisFunc}({origGenesisArgs});",
            $"genesis = {genesisFunc}({net.NTime}, {g.Nonce}, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"assert(consensus.hashGenesisBlock == uint256{{\"{origHash}\"}});",
            $"assert(consensus.hashGenesisBlock == uint256{{\"{g.BlockHashHex}\"}});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"assert(genesis.hashMerkleRoot == uint256{{\"{origMerkle}\"}});",
            $"assert(genesis.hashMerkleRoot == uint256{{\"{g.MerkleRootHex}\"}});");

        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\d+\);",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix});");

        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"bech32_hrp = \"{origBech32}\";", $"bech32_hrp = \"{net.Bech32Hrp}\";");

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

        return c;
    }

    /// <summary>
    /// Recomputes the genesis hash/merkle asserts for a network we never run (testnet4 / signet),
    /// using the branded coinbase at the network's fixed time/bits/nonce. No mining — the daemon
    /// asserts these at construction but never validates the PoW because the chain isn't run.
    /// </summary>
    private static string RecomputeUnminedAsserts(
        string c, string region, CoinSpec spec, uint time, uint bits, uint nonce,
        string origHash, string origMerkle)
    {
        var p = new GenesisParameters(
            TimestampMessage: spec.Identity.PszTimestamp,
            OutputPubKey: Convert.FromHexString(spec.Identity.GenesisPubKeyHex),
            RewardSatoshis: spec.GenesisRewardSatoshis,
            Time: time,
            Bits: bits,
            Version: 1);
        GenesisConstants g = GenesisBuilder.Compute(p, nonce);

        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"assert(consensus.hashGenesisBlock == uint256{{\"{origHash}\"}});",
            $"assert(consensus.hashGenesisBlock == uint256{{\"{g.BlockHashHex}\"}});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"assert(genesis.hashMerkleRoot == uint256{{\"{origMerkle}\"}});",
            $"assert(genesis.hashMerkleRoot == uint256{{\"{g.MerkleRootHex}\"}});");
        return c;
    }

    private static void PatchChainParamsBase(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsBaseRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        c = PatchSetEngine.ReplaceGlobalOnce(c, "(\"\", 8336)", $"(\"\", {spec.Networks["main"].RpcPort})");
        c = PatchSetEngine.ReplaceGlobalOnce(c, "(\"testnet3\", 18336)", $"(\"testnet3\", {spec.Networks["testnet"].RpcPort})");
        c = PatchSetEngine.ReplaceGlobalOnce(c, "(\"regtest\", 18443)", $"(\"regtest\", {spec.Networks["regtest"].RpcPort})");

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Brands the Namecoin executables (already named <c>namecoind</c>/<c>namecoin-*</c>) and the
    /// conf file + data directory names. CMake target names stay <c>namecoin*</c> (so build
    /// invocations keep working); only OUTPUT_NAME and the runtime filesystem names change.
    /// </summary>
    private static void PatchBranding(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();

        string cmakePath = Path.Combine(outRoot, CMakeListsRel.Replace('/', Path.DirectorySeparatorChar));
        string cmake = File.ReadAllText(cmakePath);
        var renames = new (string Target, string Output)[]
        {
            ("namecoind", $"{b.BinaryName}d"),
            ("namecoin-cli", $"{b.BinaryName}-cli"),
            ("namecoin-qt", $"{b.BinaryName}-qt"),
            ("namecoin-tx", $"{b.BinaryName}-tx"),
            ("namecoin-util", $"{b.BinaryName}-util"),
            ("namecoin-wallet", $"{b.BinaryName}-wallet"),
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

        string argsPath = Path.Combine(outRoot, ArgsRel.Replace('/', Path.DirectorySeparatorChar));
        string args = File.ReadAllText(argsPath);

        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "const char * const BITCOIN_CONF_FILENAME = \"namecoin.conf\";",
            $"const char * const BITCOIN_CONF_FILENAME = \"{b.ConfFileName}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    fs::path legacy_path = GetSpecialFolderPath(CSIDL_APPDATA) / \"Namecoin\";",
            $"    fs::path legacy_path = GetSpecialFolderPath(CSIDL_APPDATA) / \"{b.DataDirOther}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    return GetSpecialFolderPath(CSIDL_LOCAL_APPDATA) / \"Namecoin\";",
            $"    return GetSpecialFolderPath(CSIDL_LOCAL_APPDATA) / \"{b.DataDirOther}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    return pathRet / \"Library/Application Support/Namecoin\";",
            $"    return pathRet / \"Library/Application Support/{b.DataDirOther}\";");
        args = PatchSetEngine.ReplaceGlobalOnce(args,
            "    return pathRet / \".namecoin\";",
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
        sb.Append("Generated by CoinCreators from Namecoin ").Append(spec.BaseVersion)
            .Append(" — algorithm `").Append(spec.Algorithm).AppendLine("` (managed-mined genesis).");
        sb.AppendLine();
        sb.AppendLine("Inherits Namecoin's name/value (.bit) registration layer and AuxPoW merged mining.");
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
