using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates an eCash (Bitcoin ABC v0.29.2) SHA-256d clone. eCash is SHA-256d (its
/// <c>CBlockHeader::GetHash()</c> is plain SHA-256d) with Avalanche pre/post-consensus inherited
/// from the base — Avalanche performs no work on the genesis block, so genesis acceptance is the
/// ordinary Bitcoin-style path. The genesis is produced <b>compile-and-mine</b>: every
/// genesis-hash assert in <c>src/chainparams.cpp</c> is rewritten into a SHA-256d self-mining loop
/// so the <i>daemon mines its own genesis on the build box</i>, then the chain identity (coinbase
/// message is left as the inherited ABC value because ABC splits the genesis pubkey across three
/// string literals — see remarks; network magic, P2P port, base58 prefixes, cashaddr HRP, powLimit,
/// nTime/nBits/reward) is patched and the daemon/cli/tx output names + data-dir/conf branding are
/// applied.
/// </summary>
/// <remarks>
/// <para>
/// <b>ABC divergences from upstream Bitcoin Core handled here</b> (anchors do NOT match the Bitcoin
/// generator):
/// </para>
/// <list type="bullet">
/// <item><description>
/// <b>Two magic arrays.</b> ABC splits the network magic into <c>diskMagic[i]</c> (block-file magic)
/// and <c>netMagic[i]</c> (P2P wire magic) instead of a single <c>pchMessageStart[i]</c>. Both are
/// patched per network so the chain is wire- and disk-distinct.
/// </description></item>
/// <item><description>
/// <b>Genesis asserts use the old <c>uint256S("..." "...")</c> form, line-wrapped.</b> ABC's
/// chainparams predate the v29 <c>uint256{"..."}</c> literal; each assert's 64-hex string is split
/// across two adjacent string literals (and main/testnet omit the <c>0x</c> prefix, regtest keeps
/// it). The mining-loop regex tolerates one-or-more concatenated quoted chunks across newlines.
/// </description></item>
/// <item><description>
/// <b>Genesis output pubkey is split across three <c>ParseHex("..." "..." "...")</c> literals.</b>
/// There is no single-literal pubkey anchor to repoint, so the coinbase output script is left as the
/// inherited ABC value — irrelevant to genesis acceptance, which compares only the self-mined
/// <c>GetHash()</c>. (The compile-and-mine approach never needs to touch it.)
/// </description></item>
/// <item><description>
/// <b>cashaddr prefix.</b> ABC has a <c>cashaddrPrefix = gArgs.GetBoolArg("-ecash", ...) ? "ecash" :
/// "bitcoincash"</c> ternary per network (no upstream equivalent). It is re-branded to the recipe
/// bech32 HRP for both the eCash and BCH sides so generated addresses carry the coin's prefix; it is
/// not consensus-critical for genesis.
/// </description></item>
/// <item><description>
/// <b>Branding strings live in <c>src/util/system.cpp</c>,</b> not <c>src/common/args.cpp</c> (v29).
/// </description></item>
/// </list>
/// <para>
/// Why SHA-256d self-mining is sufficient and the genesis is never PoW-rejected at startup:
/// <c>ChainstateManager::AcceptBlockHeader</c> short-circuits for the genesis hash
/// (<c>if (hash != hashGenesisBlock)</c> guards the <c>CheckBlockHeader</c>/<c>CheckProofOfWork</c>
/// call), and <c>Chainstate::LoadGenesisBlock</c> writes the genesis to disk and the block index
/// directly without a PoW check. The only genesis check that runs is the constructor
/// <c>assert(consensus.hashGenesisBlock == ...)</c>, which the mining loop satisfies by definition.
/// </para>
/// </remarks>
public sealed class EcashPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string ChainParamsBaseRel = "src/chainparamsbase.cpp";
    private const string SystemCppRel = "src/util/system.cpp";
    private const string CMakeListsRel = "src/CMakeLists.txt";

    // The C++ self-mining loop replacing a genesis-hash assert. References only `genesis`/`consensus`,
    // which exist in every chainparams network scope. It spins the nonce until the block's own
    // SHA-256d GetHash() meets the compact target (genesis.nBits), prints a GENESISMINE line, and pins
    // the hash. (Mirrors the Monacoin/Groestlcoin loop; inlined because this project does not
    // reference CoinCreators.Generators.Common.)
    private const string MiningLoop =
        "{ arith_uint256 bnGenTarget; bool fNeg, fOver; bnGenTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetHash()) > bnGenTarget) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); consensus.hashGenesisBlock = genesis.GetHash(); }";

    // Genesis-hash assert, ABC's line-wrapped concatenated-literal uint256S form. Matches:
    //   assert(consensus.hashGenesisBlock ==
    //          uint256S("0001..."
    //                   "...26f"));
    // (the value may be one or more adjacent quoted chunks, with or without a leading 0x.)
    private static readonly Regex GenesisHashAssertRx = new(
        @"assert\(consensus\.hashGenesisBlock\s*==\s*uint256S\(\s*(?:""[0-9a-fA-Fx]+""\s*)+\)\);",
        RegexOptions.Singleline, TimeSpan.FromSeconds(5));

    private static readonly Regex MerkleAssertRx = new(
        @"assert\(genesis\.hashMerkleRoot\s*==\s*uint256S\(\s*(?:""[0-9a-fA-Fx]+""\s*)+\)\);",
        RegexOptions.Singleline, TimeSpan.FromSeconds(5));

    // powLimit, ABC's line-wrapped uint256S("...") form (one or more concatenated chunks).
    private static readonly Regex PowLimitRx = new(
        @"consensus\.powLimit\s*=\s*uint256S\(\s*(?:""[0-9a-fA-Fx]+""\s*)+\);",
        RegexOptions.Singleline, TimeSpan.FromSeconds(5));

    // Genesis call. ABC wraps it across lines for main/testnet and keeps regtest on one line; the
    // first arg is the time, then nonce, then nBits (0x...), nVersion, reward. Capture the
    // "genesis =" / "CreateGenesisBlock(" lead so the exact whitespace/wrapping is preserved.
    private static readonly Regex GenesisCallRx = new(
        @"(?<lead>(?:genesis\s*=\s*)?CreateGenesisBlock\(\s*)\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*(?<ver>\d+),\s*[^;]*?;",
        RegexOptions.Singleline, TimeSpan.FromSeconds(5));

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Ecash;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Ecash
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

            PatchChainParams(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; SHA-256d genesis self-mining injected (compile-and-mine)"));

            PatchChainParamsBase(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsBaseRel, "RPC ports patched"));

            PatchBranding(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (sha256d, daemon-mined)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box, so no managed constants are produced.
            return new GenerationResult(
                true, files, [], new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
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

        long reward = spec.GenesisRewardSatoshis;

        // ABC's three networks. diskMagic + netMagic both diverge from upstream's single
        // pchMessageStart; the recipe's magic is applied to BOTH arrays. cashaddr ternary
        // re-branded per network.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origDiskMagic: [0xf9, 0xbe, 0xb4, 0xd9], origNetMagic: [0xe3, 0xe1, 0xf3, 0xe8],
            origPort: 8333, origCashaddrEcash: "ecash", origCashaddrBch: "bitcoincash",
            origFixedSeeds: "pnSeed6_main",
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origDiskMagic: [0x0b, 0x11, 0x09, 0x07], origNetMagic: [0xf4, 0xe5, 0xf3, 0xf4],
            origPort: 18333, origCashaddrEcash: "ectest", origCashaddrBch: "bchtest",
            origFixedSeeds: null,
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origDiskMagic: [0xfa, 0xbf, 0xb5, 0xda], origNetMagic: [0xda, 0xb5, 0xbf, 0xfa],
            origPort: 18444, origCashaddrEcash: "ecregtest", origCashaddrBch: "bchreg",
            origFixedSeeds: null,
            spec.Economics, spec.Difficulty);

        // Genesis: let the daemon mine its own genesis (SHA-256d GetHash) for every network.
        // Every genesis-hash assert becomes the self-mining loop; every merkle assert is dropped.
        c = EnsureMiningIncludes(c);

        int injected = GenesisHashAssertRx.Count(c);
        if (injected == 0)
        {
            throw new PatchAnchorException(
                "no `assert(consensus.hashGenesisBlock == uint256S(...))` found — wrong base or already patched.");
        }

        c = GenesisHashAssertRx.Replace(c, _ => MiningLoop);
        c = MerkleAssertRx.Replace(c, _ => "/* merkle assert removed for mining */");

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origDiskMagic, byte[] origNetMagic, int origPort,
        string origCashaddrEcash, string origCashaddrBch,
        string? origFixedSeeds,
        EconomicsSpec? economics, DifficultySpec? difficulty)
    {
        // powLimit = target(nBits) so the genesis the daemon mines satisfies the chain's PoW limit.
        c = ReplaceRegexInRegion(c, region, PowLimitRx,
            $"consensus.powLimit = uint256S(\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\");");

        // Genesis call: apply recipe nTime/nBits/reward, preserve nVersion, zero the nonce (the
        // self-mining loop increments it). Preserve the captured "genesis =/CreateGenesisBlock(" lead.
        // ABC's 5th arg is a strongly-typed `Amount`, not a bare integer (upstream Bitcoin takes a
        // CAmount = int64), so the reward is emitted as `<satoshis> * SATOSHI` to construct the Amount.
        c = ReplaceRegexInRegion(c, region, GenesisCallRx,
            $"${{lead}}{net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.ParseNBits().ToString(CultureInfo.InvariantCulture)}, ${{ver}}, {reward.ToString(CultureInfo.InvariantCulture)} * SATOSHI);");

        // Magic bytes — BOTH the disk magic and the net (wire) magic.
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"diskMagic[{i}] = 0x{origDiskMagic[i]:x2};",
                $"diskMagic[{i}] = 0x{magic[i]:x2};");
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"netMagic[{i}] = 0x{origNetMagic[i]:x2};",
                $"netMagic[{i}] = 0x{magic[i]:x2};");
        }

        // P2P port.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // base58 prefixes — ABC writes std::vector<uint8_t>(1, N) (note the space after the comma
        // and the uint8_t element type, unlike upstream's `unsigned char`).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<uint8_t>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<uint8_t>(1, {net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<uint8_t>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<uint8_t>(1, {net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<uint8_t>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<uint8_t>(1, {net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // cashaddr prefix (ABC ternary). Rebrand BOTH arms to the recipe bech32 HRP so addresses
        // carry the coin's prefix regardless of the -ecash flag.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"\"{origCashaddrEcash}\" : \"{origCashaddrBch}\";",
            $"\"{net.Bech32Hrp}\" : \"{net.Bech32Hrp}\";");

        // Seed nodes: drop the base's compiled fixed seeds AND DNS seeds, add configured ones (so a
        // fresh chain can bootstrap off the build server). Only main has a pnSeed6_* fixed-seeds
        // anchor; testnet/regtest already vFixedSeeds.clear()/vSeeds.clear().
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            var sb = new StringBuilder("vFixedSeeds.clear();\n        vSeeds.clear();");
            foreach (string seed in net.Seeds)
            {
                sb.Append("\n        vSeeds.emplace_back(\"").Append(seed).Append("\");");
            }

            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"vFixedSeeds\s*=\s*std::vector<SeedSpec6>\(std::begin\(" + Regex.Escape(origFixedSeeds)
                    + @"\),\s*std::end\(" + Regex.Escape(origFixedSeeds) + @"\)\);",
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
    /// Replaces a precompiled regex match that must occur exactly once inside a region (delimited by
    /// the next <c>\nclass </c> or EOF). Used for the line-wrapped multiline ABC anchors the
    /// literal-based <see cref="PatchSetEngine"/> helpers can't express.
    /// </summary>
    private static string ReplaceRegexInRegion(string content, string regionAnchor, Regex rx, string replacement)
    {
        int start = content.IndexOf(regionAnchor, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new PatchAnchorException($"region anchor [{regionAnchor}] not found");
        }

        int searchFrom = start + regionAnchor.Length;
        int next = content.IndexOf("\nclass ", searchFrom, StringComparison.Ordinal);
        int end = next < 0 ? content.Length : next;

        string region = content[start..end];
        MatchCollection matches = rx.Matches(region);
        if (matches.Count != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one match for [{rx}] in region [{regionAnchor}], found {matches.Count}");
        }

        string patched = rx.Replace(region, replacement, 1);
        return string.Concat(content.AsSpan(0, start), patched, content.AsSpan(end));
    }

    private static void PatchChainParamsBase(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsBaseRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string c = File.ReadAllText(path);

        // ABC writes the RPC port with an inline /*rpc_port=*/ comment; each literal is unique.
        c = PatchSetEngine.ReplaceGlobalOnce(c, "/*rpc_port=*/8332",
            $"/*rpc_port=*/{spec.Networks["main"].RpcPort.ToString(CultureInfo.InvariantCulture)}");
        c = PatchSetEngine.ReplaceGlobalOnce(c, "/*rpc_port=*/18332",
            $"/*rpc_port=*/{spec.Networks["testnet"].RpcPort.ToString(CultureInfo.InvariantCulture)}");
        c = PatchSetEngine.ReplaceGlobalOnce(c, "/*rpc_port=*/18443",
            $"/*rpc_port=*/{spec.Networks["regtest"].RpcPort.ToString(CultureInfo.InvariantCulture)}");

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Brands the daemon/cli/tx output names (CMake <c>OUTPUT_NAME</c> on ABC's <c>bitcoin*</c>
    /// targets) and the conf filename + per-OS data directory names (ABC keeps these in
    /// <c>src/util/system.cpp</c>, not <c>src/common/args.cpp</c>). Target names stay <c>bitcoind</c>
    /// etc. so <c>ninja bitcoind</c> keeps working; only the emitted filename and runtime filesystem
    /// names change.
    /// </summary>
    private static void PatchBranding(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();

        // 1. Executable output names: append a guarded OUTPUT_NAME block to src/CMakeLists.txt.
        string cmakePath = Path.Combine(outRoot, CMakeListsRel.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(cmakePath))
        {
            string cmake = File.ReadAllText(cmakePath);
            var renames = new (string Target, string Output)[]
            {
                ("bitcoind", $"{b.BinaryName}d"),
                ("bitcoin-cli", $"{b.BinaryName}-cli"),
                ("bitcoin-tx", $"{b.BinaryName}-tx"),
                ("bitcoin-wallet", $"{b.BinaryName}-wallet"),
                ("bitcoin-chainstate", $"{b.BinaryName}-chainstate"),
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
            files.Add(new GeneratedFile(CMakeListsRel, "executable output names branded (CMake OUTPUT_NAME)"));
        }

        // 2 + 3. Conf filename and data directory names: src/util/system.cpp.
        string sysPath = Path.Combine(outRoot, SystemCppRel.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(sysPath))
        {
            string s = File.ReadAllText(sysPath);

            s = PatchSetEngine.ReplaceGlobalOnce(s,
                "const char *const BITCOIN_CONF_FILENAME = \"bitcoin.conf\";",
                $"const char *const BITCOIN_CONF_FILENAME = \"{b.ConfFileName}\";");

            s = PatchSetEngine.ReplaceGlobalOnce(s,
                "return GetSpecialFolderPath(CSIDL_APPDATA) / \"Bitcoin\";",
                $"return GetSpecialFolderPath(CSIDL_APPDATA) / \"{b.DataDirOther}\";");
            s = PatchSetEngine.ReplaceGlobalOnce(s,
                "return pathRet / \".bitcoin\";",
                $"return pathRet / \".{b.BinaryName}\";");

            File.WriteAllText(sysPath, s);
            files.Add(new GeneratedFile(SystemCppRel, "conf filename + data dirs branded"));
        }
    }

    /// <summary>
    /// Ensures the headers the self-mining loop needs are included: <c>&lt;cstdio&gt;</c> for
    /// <c>fprintf</c> and <c>&lt;arith_uint256.h&gt;</c> for <c>arith_uint256</c>/<c>UintToArith256</c>.
    /// ABC's <c>src/chainparams.cpp</c> includes neither, so both are injected after the
    /// <c>&lt;chainparams.h&gt;</c> header.
    /// </summary>
    private static string EnsureMiningIncludes(string c)
    {
        var needed = new List<string>(2);
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            needed.Add("#include <cstdio>");
        }

        if (!c.Contains("#include <arith_uint256.h>", StringComparison.Ordinal))
        {
            needed.Add("#include <arith_uint256.h>");
        }

        if (needed.Count == 0)
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include <chainparams.h>",
            "#include <chainparams.h>\n" + string.Join("\n", needed));
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "sha256d",
            ["note"] = "Genesis is mined by the daemon on first start (compile-and-mine self-mining loop). "
                + "eCash/ABC CBlockHeader::GetHash() is SHA-256d (block identity); the genesis is never "
                + "PoW-checked at startup (AcceptBlockHeader short-circuits the genesis hash; "
                + "LoadGenesisBlock writes it directly). Avalanche performs no work on the genesis. "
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
                ["algorithm"] = "sha256d",
                ["minedBy"] = "daemon",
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
        sb.Append("Generated by CoinCreators from eCash (Bitcoin ABC) ").Append(spec.BaseVersion)
            .Append(" — Proof of Work, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (compile-and-mine self-mining loop).");
        sb.AppendLine("eCash's `CBlockHeader::GetHash()` is SHA-256d (block identity), which is what the");
        sb.AppendLine("genesis assert checks; the genesis is not PoW-checked at startup and Avalanche does no");
        sb.AppendLine("work on it. On first start each network prints a `GENESISMINE` line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase output script is inherited from the ABC base (its pubkey is split across");
        sb.AppendLine(" three string literals, so it is not repointed; compile-and-mine never needs it).");
        sb.AppendLine();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            sb.Append("## ").AppendLine(network);
            sb.Append("- nTime: ").Append(net.NTime.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- nBits: ").AppendLine(net.NBits);
            sb.Append("- magic (disk+net): ").Append(net.MagicBytes)
                .Append(", p2p port: ").Append(net.P2pPort.ToString(CultureInfo.InvariantCulture))
                .Append(", rpc port: ").Append(net.RpcPort.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- base58 prefixes: pubkey ").Append(net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture))
                .Append(", script ").Append(net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture))
                .Append(", secret ").Append(net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- cashaddr/bech32 HRP: ").AppendLine(net.Bech32Hrp);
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
}
