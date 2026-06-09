using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CoinCreators.Core;
using CoinCreators.Generators.Common;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pos;

/// <summary>
/// Generates a PIVX (v5.6.1) Proof-of-Stake clone. PIVX's <c>GetHash()</c> is Quark, not SHA-256d,
/// so the genesis cannot be mined in managed code. Instead this generator copies the base tree,
/// rewrites the chain-identity values in <c>src/chainparams.cpp</c> (timestamp, output script,
/// magic bytes, default port, base58 prefixes, sapling bech32 HRP, genesis reward) per network, and
/// uses <see cref="GenesisH0"/> to replace every genesis-hash assert with a self-mining loop so the
/// daemon mines its own Quark genesis on first start (proven on Dash/X11). PoS activation is pulled
/// to a low height so a fresh chain stakes quickly. The result carries an empty genesis dictionary;
/// the real constants are emitted by the daemon on the build box.
/// </summary>
public sealed class PivxPosGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";
    private const string ValidationRel = "src/validation.cpp";
    private const string ConsensusHRel = "src/consensus/consensus.h";

    // Shared genesis-helper literals (single CreateGenesisBlock helper; one global edit each).
    private const string OrigPszTimestamp =
        "\"U.S. News & World Report Jan 28 2016 With His Absence, Trump Dominates Another Debate\"";

    private const string OrigGenesisOutputHex =
        "04c10e83b2703ccf322f7dbd62dd5855ac7c10bd055814ce121ba32607d573b8810c02c0582aed05b4deb9c4b77b26d92428c61256cd42774babea0a073b2ed0c9";

    // GetBlockValue: the complete function body anchor and its simplified replacement template.
    // Applied only when economics.initialBlockRewardSatoshis is set.
    private const string OrigGetBlockValueBody =
        """
        CAmount GetBlockValue(int nHeight)
        {
            // Set V5.5 upgrade block for regtest as well as testnet and mainnet
            const int nLast = Params().GetConsensus().vUpgrades[Consensus::UPGRADE_V5_5].nActivationHeight;

            // Regtest block reward reduction schedule
            if (Params().IsRegTestNet()) {
                // Reduce regtest block value after V5.5 upgrade
                if (nHeight > nLast) return 10 * COIN;
                return 250 * COIN;
            }
            // Testnet high-inflation blocks [2, 200] with value 250k PIV
            const bool isTestnet = Params().IsTestnet();
            if (isTestnet && nHeight < 201 && nHeight > 1) {
                return 250000 * COIN;
            }
            // Mainnet/Testnet block reward reduction schedule
            const int nZerocoinV2 = Params().GetConsensus().vUpgrades[Consensus::UPGRADE_ZC_V2].nActivationHeight;
            if (nHeight > nLast) return 10 * COIN;
            if (nHeight > nZerocoinV2) return 5 * COIN;
            if (nHeight > 648000) return 4.5 * COIN;
            if (nHeight > 604800) return 9 * COIN;
            if (nHeight > 561600) return 13.5 * COIN;
            if (nHeight > 518400) return 18 * COIN;
            if (nHeight > 475200) return 22.5 * COIN;
            if (nHeight > 432000) return 27 * COIN;
            if (nHeight > 388800) return 31.5 * COIN;
            if (nHeight > 345600) return 36 * COIN;
            if (nHeight > 302400) return 40.5 * COIN;
            if (nHeight > 151200) return 45 * COIN;
            if (nHeight > 86400) return 225 * COIN;
            if (nHeight != 1) return 250 * COIN;
            // Premine for 6 masternodes at block 1
            return 60001 * COIN;
        }
        """;

    // mapCheckpoints main-net anchor: the original PIVX mainnet checkpoint block plus the
    // surrounding CCheckpointData struct. Applied only when checkpointing.static is set.
    // The anchor covers only the mapCheckpoints variable and data struct (before any class region).
    private const string OrigMapCheckpointsAnchorStart = "static MapCheckpoints mapCheckpoints = {";

    // DEFAULT_MAX_REORG_DEPTH anchor in src/consensus/consensus.h.
    private const string OrigMaxReorgDepth = "static const int DEFAULT_MAX_REORG_DEPTH = 100;";

    // The PIVX program names (autotools). Source/.rc filenames are intentionally left unchanged.
    private static readonly (string Region, string PivxName)[] NetworkClasses =
    [
        ("class CMainParams", "main"),
        ("class CTestNetParams", "testnet"),
        ("class CRegTestParams", "regtest"),
    ];

    // Per-network originals for fields that differ across networks in the PIVX base.
    private static readonly Dictionary<string, (bool OrigAllowMinDiff, bool OrigNoRetarget, string OrigMaxMoney)>
        PerNetworkDiffDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["class CMainParams"]    = (false, false, "21000000 * COIN"),
        ["class CTestNetParams"] = (true,  false, "21000000 * COIN"),
        ["class CRegTestParams"] = (true,  true,  "43199500 * COIN"),
    };

    public CoinFamily Family => CoinFamily.Pos;

    public BaseChain Base => BaseChain.Pivx;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Pivx;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + PoS params patched; genesis self-mining injected"));

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names rebranded (autotools)"));

            if (spec.Economics?.InitialBlockRewardSatoshis is not null)
            {
                PatchGetBlockValue(spec.Economics.InitialBlockRewardSatoshis.Value, context.OutputPath);
                files.Add(new GeneratedFile(ValidationRel, "GetBlockValue simplified to configured base reward"));
            }

            if (spec.Checkpointing?.MaxReorgDepth is not null)
            {
                PatchMaxReorgDepth(spec.Checkpointing.MaxReorgDepth.Value, context.OutputPath);
                files.Add(new GeneratedFile(ConsensusHRel, "DEFAULT_MAX_REORG_DEPTH patched to recipe value"));
            }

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

        // Two global edits to the shared genesis helper (pszTimestamp + genesis output pubkey hex).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisOutputHex, spec.Identity.GenesisPubKeyHex);

        // Optional: static checkpoints for mainnet (before any class region).
        if (spec.Checkpointing?.Static is { Count: > 0 } staticCps)
        {
            c = PatchMainCheckpoints(c, staticCps);
        }

        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], spec.GenesisRewardSatoshis,
            origMagic: [0x90, 0xc4, 0xfd, 0xe9], origPort: 51472,
            origGenesisCall: "genesis = CreateGenesisBlock(1454124731, 2402015, 0x1e0ffff0, 1, 250 * COIN);",
            origBech32: "ps", origPosActivationHeight: "259201", patchPos: true,
            origFixedSeeds: "chainparams_seed_main",
            economics: spec.Economics, difficulty: spec.Difficulty);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], spec.GenesisRewardSatoshis,
            origMagic: [0xf5, 0xe6, 0xd5, 0xca], origPort: 51474,
            origGenesisCall: "genesis = CreateGenesisBlock(1454124731, 2402015, 0x1e0ffff0, 1, 250 * COIN);",
            origBech32: "ptestsapling", origPosActivationHeight: null, patchPos: false,
            origFixedSeeds: "chainparams_seed_test",
            economics: spec.Economics, difficulty: spec.Difficulty);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], spec.GenesisRewardSatoshis,
            origMagic: [0xa1, 0xcf, 0x7e, 0xac], origPort: 51476,
            origGenesisCall: "genesis = CreateGenesisBlock(1454124731, 1, 0x207fffff, 1, 250 * COIN);",
            origBech32: "ptestsapling", origPosActivationHeight: null, patchPos: false,
            origFixedSeeds: null,
            economics: spec.Economics, difficulty: spec.Difficulty);

        // Let the daemon mine its own Quark genesis (every `assert(consensus.hashGenesisBlock ==
        // uint256S("0x..."))` becomes a self-mining loop; merkle asserts are dropped).
        (string text, int _) = GenesisH0.InjectMiningLoops(c);
        c = text;

        // GenesisH0 only adds `#include <cstdio>` when it finds `#include <chainparams.h>`; PIVX uses
        // the quoted form, so ensure <cstdio> for fprintf ourselves.
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(
                c,
                "#include \"chainparams.h\"",
                "#include \"chainparams.h\"\n#include <cstdio>");
        }

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall,
        string origBech32, string? origPosActivationHeight, bool patchPos, string? origFixedSeeds,
        EconomicsSpec? economics, DifficultySpec? difficulty)
    {
        // Genesis call: keep the daemon-mined nNonce slot as 0 (the self-mining loop increments it),
        // apply the recipe nTime/nBits/reward. The merkle/hash asserts are rewritten by GenesisH0.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime}, 0, {net.NBits}, 1, {FormatReward(reward)});");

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

        // base58 prefixes. PIVX writes `std::vector<unsigned char>(1, N)` (comma + space).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, {net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, {net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, {net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Sapling bech32 HRP (PIVX has no SegWit `bech32_hrp`; the primary HRP is the shielded
        // payment address). The original value is uniquely aligned with whitespace before the '='.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            $"bech32HRPs\\[SAPLING_PAYMENT_ADDRESS\\]\\s*=\\s*\"{System.Text.RegularExpressions.Regex.Escape(origBech32)}\";",
            $"bech32HRPs[SAPLING_PAYMENT_ADDRESS] = \"{net.Bech32Hrp}\";");

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND
        // its DNS seeds, then add the configured ones (PIVX uses the two-arg emplace_back form).
        // Only main/testnet pass a fixed-seeds anchor; regtest has none and is left untouched.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<uint8_t>(std::begin({origFixedSeeds}), std::end({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // PoS: pull UPGRADE_POS activation to a low height so a fresh mainnet chain stakes quickly.
        // testnet/regtest already activate PoS at height ~201/251, so they are left at PIVX defaults.
        if (patchPos && origPosActivationHeight is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.vUpgrades\[Consensus::UPGRADE_POS\]\.nActivationHeight\s*=\s*{origPosActivationHeight};",
                "consensus.vUpgrades[Consensus::UPGRADE_POS].nActivationHeight           = 201;");
        }

        // Optional economics knobs.
        if (economics?.BlockTargetSpacingSeconds is { } spacing)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                "consensus.nTargetSpacing = 1 * 60;",
                $"consensus.nTargetSpacing = {spacing.ToString(CultureInfo.InvariantCulture)};");
        }

        if (economics?.MaxMoneySatoshis is { } maxMoney)
        {
            (bool _, bool _, string origMaxMoney) = PerNetworkDiffDefaults[region];
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.nMaxMoneyOut = {origMaxMoney};",
                $"consensus.nMaxMoneyOut = {maxMoney.ToString(CultureInfo.InvariantCulture)};");
        }

        // Optional difficulty knobs.
        if (difficulty?.AllowMinDifficultyBlocks is { } allowMin)
        {
            (bool origAllowMin, bool _, string _) = PerNetworkDiffDefaults[region];
            string origStr = origAllowMin ? "true" : "false";
            string newStr = allowMin ? "true" : "false";
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.fPowAllowMinDifficultyBlocks = {origStr};",
                $"consensus.fPowAllowMinDifficultyBlocks = {newStr};");
        }

        if (difficulty?.NoRetargeting is { } noRetarget)
        {
            (bool _, bool origNoRetarget, string _) = PerNetworkDiffDefaults[region];
            string origStr = origNoRetarget ? "true" : "false";
            string newStr = noRetarget ? "true" : "false";
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.fPowNoRetargeting = {origStr};",
                $"consensus.fPowNoRetargeting = {newStr};");
        }

        return c;
    }

    /// <summary>
    /// Replaces the mainnet <c>mapCheckpoints</c> block with the recipe's static checkpoints.
    /// The anchor is the start of the static variable declaration; we locate the closing brace
    /// of the <c>CCheckpointData data</c> struct that follows it and replace the whole span.
    /// </summary>
    private static string PatchMainCheckpoints(string c, IReadOnlyList<CheckpointSpec> checkpoints)
    {
        // Anchor: the full original mapCheckpoints + CCheckpointData block.
        // We replace from "static MapCheckpoints mapCheckpoints = {" up to and including the
        // closing "static const CCheckpointData data = { ... };" block that consumes it.
        // Strategy: locate the anchor start, find the second closing "};" after it (the
        // mapCheckpoints closing and the data struct closing), and replace that whole span.
        int anchorStart = c.IndexOf(OrigMapCheckpointsAnchorStart, StringComparison.Ordinal);
        if (anchorStart < 0)
        {
            throw new PatchAnchorException(
                $"expected to find mapCheckpoints anchor [{OrigMapCheckpointsAnchorStart}]");
        }

        // Find the end of the CCheckpointData data struct that immediately follows.
        // Pattern: locate "static const CCheckpointData data = {" and its closing "};".
        const string dataStructAnchor = "\nstatic const CCheckpointData data = {";
        int dataStart = c.IndexOf(dataStructAnchor, anchorStart, StringComparison.Ordinal);
        if (dataStart < 0)
        {
            throw new PatchAnchorException("expected CCheckpointData data struct after mapCheckpoints");
        }

        int closePos = c.IndexOf("};", dataStart + dataStructAnchor.Length, StringComparison.Ordinal);
        if (closePos < 0)
        {
            throw new PatchAnchorException("expected closing }; of CCheckpointData data struct");
        }

        int anchorEnd = closePos + "};".Length;

        // Build replacement.
        var sb = new StringBuilder();
        sb.AppendLine("static MapCheckpoints mapCheckpoints = {");
        foreach (CheckpointSpec cp in checkpoints)
        {
            sb.Append("    {").Append(cp.Height.ToString(CultureInfo.InvariantCulture))
              .Append(", uint256S(\"").Append(cp.Hash).AppendLine("\")},");
        }
        sb.Append("};");

        // Append the unchanged CCheckpointData data struct (we keep it as a fixed stub).
        sb.Append("""


static const CCheckpointData data = {
    &mapCheckpoints,
    1454124731,
    0,
    3000};
""");

        return string.Concat(c.AsSpan(0, anchorStart), sb.ToString(), c.AsSpan(anchorEnd));
    }

    /// <summary>
    /// Replaces the entire body of <c>GetBlockValue</c> in <c>src/validation.cpp</c> with a
    /// simplified single-reward function using the recipe's <c>initialBlockRewardSatoshis</c>.
    /// The premine at height 1 (60001 * COIN in the PIVX base) is preserved unchanged so the
    /// masternode bootstrapping mechanism is not broken by the substitution.
    /// </summary>
    private static void PatchGetBlockValue(long rewardSatoshis, string outRoot)
    {
        string path = Path.Combine(outRoot, ValidationRel.Replace('/', Path.DirectorySeparatorChar));
        string v = File.ReadAllText(path);

        // Normalise line endings for matching then restore original endings after.
        bool hasCrLf = v.Contains("\r\n", StringComparison.Ordinal);
        string normalised = hasCrLf ? v.Replace("\r\n", "\n", StringComparison.Ordinal) : v;

        string target = OrigGetBlockValueBody;
        if (!normalised.Contains(target, StringComparison.Ordinal))
        {
            throw new PatchAnchorException(
                "GetBlockValue function body not found in src/validation.cpp — base tree may have drifted");
        }

        string simplifiedBody =
            "CAmount GetBlockValue(int nHeight)\n" +
            "{\n" +
            "    if (nHeight == 1) return 60001 * COIN;  // premine\n" +
            $"    return {rewardSatoshis.ToString(CultureInfo.InvariantCulture)};  // base reward (satoshis)\n" +
            "}";

        string patched = normalised.Replace(target, simplifiedBody, StringComparison.Ordinal);
        if (hasCrLf)
        {
            patched = patched.Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        File.WriteAllText(path, patched);
    }

    /// <summary>
    /// Patches <c>DEFAULT_MAX_REORG_DEPTH</c> in <c>src/consensus/consensus.h</c> to the recipe
    /// value. This is the runtime default used by the PIVX <c>-maxreorg</c> CLI argument; there is
    /// no <c>consensus.nMaxReorganizationDepth</c> chainparams field in PIVX v5.6.1.
    /// </summary>
    private static void PatchMaxReorgDepth(int depth, string outRoot)
    {
        string path = Path.Combine(outRoot, ConsensusHRel.Replace('/', Path.DirectorySeparatorChar));
        string h = File.ReadAllText(path);

        h = PatchSetEngine.ReplaceGlobalOnce(h, OrigMaxReorgDepth,
            $"static const int DEFAULT_MAX_REORG_DEPTH = {depth.ToString(CultureInfo.InvariantCulture)};");

        File.WriteAllText(path, h);
    }

    /// <summary>
    /// Renames the autotools program names (<c>pivxd</c>/<c>pivx-cli</c>/<c>pivx-tx</c>) to the coin
    /// branding. In autotools a program's name appears in <c>bin_PROGRAMS</c> AND as the prefix of
    /// its per-program variables (<c>pivxd_SOURCES</c>, <c>pivx_cli_LDADD</c>, …) where '-' becomes
    /// '_'. We rename both, but deliberately leave the <c>.cpp</c>/<c>.rc</c> source filenames
    /// (e.g. <c>pivxd.cpp</c>) untouched — autotools allows <c>mooncoind_SOURCES = pivxd.cpp</c>, so
    /// the existing source files still drive the renamed program.
    /// </summary>
    /// <remarks>
    /// Renames BOTH the <c>bin_PROGRAMS</c> entries AND every line-leading per-program automake
    /// variable for the daemon/cli/tx triple (prefix-based, any suffix) via
    /// <see cref="MakefileProgramRenamer"/>, so the build emits a coin-named daemon (not <c>pivxd</c>).
    /// PIVX lists <c>pivx-cli</c> and <c>pivx-tx</c> on one <c>bin_PROGRAMS +=</c> line; the renamer
    /// handles multiple programs per line. PIVX's <c>pivx-wallet</c>/<c>pivx-util</c> are left alone.
    /// </remarks>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileAmRel.Replace('/', Path.DirectorySeparatorChar));
        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "pivx", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "quark",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "Read the GENESISMINE line from stderr and pin the printed hash.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "quark",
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
        sb.Append("Generated by CoinCreators from PIVX ").Append(spec.BaseVersion)
            .Append(" — Proof of Stake, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (Quark `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("PoS: `UPGRADE_POS` pulled to height 201 on mainnet so a fresh chain stakes quickly.");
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
            sb.Append("- sapling bech32 HRP: ").AppendLine(net.Bech32Hrp);
            sb.AppendLine();
        }

        if (spec.Economics is not null)
        {
            sb.AppendLine("## Economics");
            if (spec.Economics.BlockTargetSpacingSeconds is { } spacing)
            {
                sb.Append("- block spacing: ").Append(spacing.ToString(CultureInfo.InvariantCulture)).AppendLine(" seconds");
            }

            if (spec.Economics.InitialBlockRewardSatoshis is { } reward)
            {
                sb.Append("- base block reward: ").Append(reward.ToString(CultureInfo.InvariantCulture)).AppendLine(" satoshis");
            }

            if (spec.Economics.MaxMoneySatoshis is { } maxMoney)
            {
                sb.Append("- max money: ").Append(maxMoney.ToString(CultureInfo.InvariantCulture)).AppendLine(" satoshis");
            }

            sb.AppendLine();
        }

        if (spec.Checkpointing is not null)
        {
            sb.AppendLine("## Checkpointing");
            if (spec.Checkpointing.MaxReorgDepth is { } depth)
            {
                sb.Append("- max reorg depth: ").Append(depth.ToString(CultureInfo.InvariantCulture)).AppendLine();
            }

            if (spec.Checkpointing.Static is { Count: > 0 } staticCps)
            {
                sb.AppendLine("- static checkpoints:");
                foreach (CheckpointSpec cp in staticCps)
                {
                    sb.Append("  - height ").Append(cp.Height.ToString(CultureInfo.InvariantCulture))
                      .Append(": ").AppendLine(cp.Hash);
                }
            }

            sb.AppendLine();
        }

        File.WriteAllText(Path.Combine(outRoot, "COIN.md"), sb.ToString());
    }

    private static string FormatReward(long satoshis) => satoshis.ToString(CultureInfo.InvariantCulture);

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
