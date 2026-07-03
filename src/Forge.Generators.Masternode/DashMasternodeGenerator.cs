using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Dash (v23.1.3) Masternode clone. Dash's <c>GetHash()</c> is X11, not SHA-256d, so the
/// genesis cannot be mined in managed code. Instead this generator copies the base tree, rewrites the
/// chain-identity values in <c>src/chainparams.cpp</c> (timestamp, genesis output pubkey, magic bytes,
/// default port, base58 prefixes, genesis reward, masternode-payment start height) per network, and
/// uses <see cref="GenesisH0"/> to replace every genesis-hash assert with a self-mining loop so the
/// daemon mines its own X11 genesis on first start (already proven on Dash/X11: dashd mined a fresh
/// genesis and accepted it). The result carries an empty genesis dictionary; the real constants are
/// emitted by the daemon on the build box.
/// </summary>
/// <remarks>
/// Dash defines FOUR network classes in <c>src/chainparams.cpp</c>: <c>CMainParams</c>,
/// <c>CTestNetParams</c>, <c>CDevNetParams</c>, <c>CRegTestParams</c>. The recipe supplies only the
/// three canonical networks (main/testnet/regtest); Dash's extra devnet reuses the testnet identity.
/// Dash has NO SegWit <c>bech32_hrp</c>, so no HRP is patched. Masternode collateral (1000 DASH) is
/// enforced through DIP3/ProTx (EvoDB), not a single chainparams constant, so it is intentionally NOT
/// patched  -  the Dash default is fine for a demo.
/// </remarks>
public sealed class DashMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";
    private const string ValidationRel = "src/validation.cpp";

    // Exact, unique anchors from Dash v23.1.3 src/validation.cpp for the configurable reward split.
    // GetBlockSubsidyHelper: treasury/governance share (/5 = 20% once v20 is active).
    private const string OrigTreasuryShare = "nSubsidy / (fV20Active ? 5 : 10)";

    // GetMasternodePayment (v20 branch): masternode share of the non-treasury block portion (75%).
    private const string OrigMasternodeShare = "blockValue * 3 / 4";

    // Marker appended to both patched expressions so the override is greppable in generated source.
    private const string RewardSplitComment = " // recipe reward-split override";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"Wired 09/Jan/2014 The Grand Experiment Goes Live: Overstock.com Is Now Accepting Bitcoins\"";

    private const string OrigGenesisOutputHex =
        "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly (Dash regtest
    // already uses 240; main/testnet ship with 100000/4010).
    private const int MasternodePaymentsStartBlock = 240;

    // Exact anchor strings from Dash v23.1.3 src/chainparams.cpp (per-network, verified by inspection).
    // These appear in every network class (CMainParams/CTestNetParams/CDevNetParams/CRegTestParams).
    private const string OrigPowTargetTimespan = "consensus.nPowTargetTimespan = 24 * 60 * 60; // Dash: 1 day";
    private const string OrigPowTargetSpacing = "consensus.nPowTargetSpacing = 2.5 * 60; // Dash: 2.5 minutes";

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Dash;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Dash;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + masternode params patched; X11 genesis self-mining injected"));

            if (spec.Masternode?.RewardSplit is { } rewardSplit)
            {
                PatchValidation(rewardSplit, context.OutputPath);
                files.Add(new GeneratedFile(ValidationRel, "configurable masternode reward split (treasury + masternode shares) patched on the v20 reward path"));
            }

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names rebranded (autotools)"));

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

        NetworkSpec main = spec.Networks["main"];
        NetworkSpec testnet = spec.Networks["testnet"];
        NetworkSpec regtest = spec.Networks["regtest"];

        c = PatchNetwork(c, "class CMainParams", main, spec.GenesisRewardSatoshis,
            origMagic: [0xbf, 0x0c, 0x6b, 0xbd], origPort: 9999,
            origGenesisCall: "genesis = CreateGenesisBlock(1390095618, 28917698, 0x1e0ffff0, 1, 50 * COIN);",
            origMasternodeStart: "100000",
            origAllowMinDiff: "false", origNoRetargeting: "false", origFixedSeeds: "chainparams_seed_main",
            economics: spec.Economics, difficulty: spec.Difficulty, checkpointing: spec.Checkpointing);

        c = PatchNetwork(c, "class CTestNetParams", testnet, spec.GenesisRewardSatoshis,
            origMagic: [0xce, 0xe2, 0xca, 0xff], origPort: 19999,
            origGenesisCall: "genesis = CreateGenesisBlock(1390666206UL, 3861367235UL, 0x1e0ffff0, 1, 50 * COIN);",
            origMasternodeStart: "4010",
            origAllowMinDiff: "true", origNoRetargeting: "false", origFixedSeeds: "chainparams_seed_test",
            economics: spec.Economics, difficulty: spec.Difficulty, checkpointing: spec.Checkpointing);

        // Dash's extra devnet has no recipe entry: reuse the testnet identity values. Devnet/regtest
        // already clear their seeds, so no fixed-seeds anchor is patched there.
        c = PatchNetwork(c, "class CDevNetParams", testnet, spec.GenesisRewardSatoshis,
            origMagic: [0xe2, 0xca, 0xff, 0xce], origPort: 19799,
            origGenesisCall: "genesis = CreateGenesisBlock(1417713337, 1096447, 0x207fffff, 1, 50 * COIN);",
            origMasternodeStart: "4010",
            origAllowMinDiff: "true", origNoRetargeting: "false", origFixedSeeds: null,
            economics: spec.Economics, difficulty: spec.Difficulty, checkpointing: spec.Checkpointing);

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so do not patch that anchor here.
        c = PatchNetwork(c, "class CRegTestParams", regtest, spec.GenesisRewardSatoshis,
            origMagic: [0xfc, 0xc1, 0xb7, 0xdc], origPort: 19899,
            origGenesisCall: "genesis = CreateGenesisBlock(1417713337, 1096447, 0x207fffff, 1, 50 * COIN);",
            origMasternodeStart: null,
            origAllowMinDiff: "true", origNoRetargeting: "true", origFixedSeeds: null,
            economics: spec.Economics, difficulty: spec.Difficulty, checkpointing: spec.Checkpointing);

        // Let the daemon mine its own X11 genesis for every network (every `assert(consensus.
        // hashGenesisBlock == uint256S("0x..."))` becomes a self-mining loop; merkle asserts are
        // dropped). Dash uses `#include <chainparams.h>` (angle brackets) so GenesisH0 auto-adds
        // <cstdio>; we still ensure it below in case the include form ever drifts.
        (string text, int _) = GenesisH0.InjectMiningLoops(c);
        c = text;

        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(
                c,
                "#include <chainparams.h>",
                "#include <chainparams.h>\n#include <cstdio>");
        }

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Applies the configurable masternode reward split to <c>src/validation.cpp</c>. The split lives
    /// in two expressions (not in chainparams): the treasury/governance share in
    /// <c>GetBlockSubsidyHelper</c> and the masternode share in <c>GetMasternodePayment</c>'s v20 branch.
    /// Both anchors are unique in the file, so a single global replace each is exact and fail-loud.
    /// Verify: gov=20, mn=60, miner=20 reproduces the stock <c>nSubsidy / (fV20Active ? 5 : 10)</c> (/5)
    /// and <c>blockValue * 3 / 4</c> exactly.
    /// </summary>
    private static void PatchValidation(RewardSplitSpec rs, string outRoot)
    {
        string path = Path.Combine(outRoot, ValidationRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            throw new PatchAnchorException(
                $"masternode reward split requested but {ValidationRel} was not found in the base tree at [{path}]");
        }

        string c = File.ReadAllText(path);

        // Treasury/governance: nSubsidy / (fV20Active ? 5 : 10)  ->  nSubsidy * {gov} / 100
        c = PatchSetEngine.ReplaceGlobalOnce(
            c,
            OrigTreasuryShare,
            $"nSubsidy * {rs.GovernancePercent.ToString(CultureInfo.InvariantCulture)} / 100{RewardSplitComment}");

        // Masternode share of the non-treasury block portion:
        // blockValue * 3 / 4  ->  blockValue * {mn} / ({mn} + {miner})  (miner gets the remainder)
        c = PatchSetEngine.ReplaceGlobalOnce(
            c,
            OrigMasternodeShare,
            $"blockValue * {rs.MasternodePercent.ToString(CultureInfo.InvariantCulture)} / ({rs.MasternodePercent.ToString(CultureInfo.InvariantCulture)} + {rs.MinerPercent.ToString(CultureInfo.InvariantCulture)}){RewardSplitComment}");

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall, string? origMasternodeStart,
        string origAllowMinDiff, string origNoRetargeting, string? origFixedSeeds,
        EconomicsSpec? economics, DifficultySpec? difficulty, CheckpointingSpec? checkpointing)
    {
        // Genesis call: keep the daemon-mined nNonce slot as 0 (the self-mining loop increments it),
        // apply the recipe nTime/nBits/reward. The merkle/hash asserts are rewritten by GenesisH0.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");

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

        // base58 prefixes. Dash writes `std::vector<unsigned char>(1,N)` (no space after the comma);
        // SECRET_KEY is alignment-padded before the '=', so the regex tolerates the spacing.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND
        // its DNS seeds, then add the configured ones. Only main/testnet pass a fixed-seeds anchor;
        // devnet/regtest already clear seeds and are left untouched.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<uint8_t>(std::begin({origFixedSeeds}), std::end({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: false));
        }

        // Masternode payments start low so a fresh chain pays masternodes quickly. Regtest already
        // ships 240, so its anchor is null and left untouched.
        if (origMasternodeStart is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.nMasternodePaymentsStartBlock\s*=\s*{origMasternodeStart};",
                $"consensus.nMasternodePaymentsStartBlock = {MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture)};");
        }

        // --- Optional economics knobs (applied only when recipe field is non-null) ---

        // blockTargetSpacingSeconds -> consensus.nPowTargetSpacing
        if (economics?.BlockTargetSpacingSeconds is int spacing)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                OrigPowTargetSpacing,
                $"consensus.nPowTargetSpacing = {spacing.ToString(CultureInfo.InvariantCulture)}; // recipe override");
        }

        // subsidyHalvingIntervalBlocks -> consensus.nSubsidyHalvingInterval
        // Note: Dash uses a smooth difficulty-based subsidy decay (not a hard halving), but the
        // nSubsidyHalvingInterval field controls the cadence of the ~7.1%/year reduction loop.
        if (economics?.SubsidyHalvingIntervalBlocks is int halvingInterval)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nSubsidyHalvingInterval\s*=\s*\d+;[^\n]*",
                $"consensus.nSubsidyHalvingInterval = {halvingInterval.ToString(CultureInfo.InvariantCulture)};");
        }

        // --- Optional difficulty knobs (applied only when recipe field is non-null) ---

        // powTargetTimespanSeconds -> consensus.nPowTargetTimespan
        if (difficulty?.PowTargetTimespanSeconds is int timespan)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                OrigPowTargetTimespan,
                $"consensus.nPowTargetTimespan = {timespan.ToString(CultureInfo.InvariantCulture)}; // recipe override");
        }

        // allowMinDifficultyBlocks -> consensus.fPowAllowMinDifficultyBlocks
        if (difficulty?.AllowMinDifficultyBlocks is bool allowMin)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.fPowAllowMinDifficultyBlocks = {origAllowMinDiff};",
                $"consensus.fPowAllowMinDifficultyBlocks = {(allowMin ? "true" : "false")};");
        }

        // noRetargeting -> consensus.fPowNoRetargeting
        if (difficulty?.NoRetargeting is bool noRetarget)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"consensus.fPowNoRetargeting = {origNoRetargeting};",
                $"consensus.fPowNoRetargeting = {(noRetarget ? "true" : "false")};");
        }

        // --- Optional checkpointing knobs ---

        // static checkpoints -> replace the checkpointData inner map.
        // Dash v23.1.3 uses two syntaxes: main/testnet/regtest use `checkpointData = { { ... } };`
        // and devnet uses `checkpointData = (CCheckpointData) { { ... } };`. The regex matches both.
        // The block is terminated by `};` on a line that ends the struct initializer.  We match from
        // `checkpointData =` through the outer closing `}` followed immediately by the terminating `;`
        // using a two-close-brace sentinel, which is unique to the checkpointData block structure.
        if (checkpointing?.Static is { Count: > 0 } staticCheckpoints)
        {
            var sb = new StringBuilder();
            foreach (CheckpointSpec cp in staticCheckpoints)
            {
                sb.Append("                {").Append(cp.Height.ToString(CultureInfo.InvariantCulture))
                  .Append(", uint256S(\"0x").Append(cp.Hash).AppendLine("\")},");
            }

            // Strip the trailing newline so the closing braces align correctly.
            string entries = sb.ToString().TrimEnd('\n', '\r');

            // Pattern: from `checkpointData =` (optional CCheckpointData cast) through the two
            // nested closing braces `} }` (inner map close + outer struct-init close). Singleline
            // mode (already active in ReplaceInRegionRegex) lets [\s\S] match newlines.
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"checkpointData\s*=\s*(?:\(CCheckpointData\)\s*)?\{[\s\S]*?\}\s*\}",
                $"checkpointData = {{\n            {{\n{entries}\n            }}}}");
        }

        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>dashd</c>/<c>dash-cli</c>/<c>dash-tx</c>) to the coin
    /// branding. In autotools a program's name appears in <c>bin_PROGRAMS</c> AND as the prefix of its
    /// per-program variables (<c>dashd_SOURCES</c>, <c>dash_cli_LDADD</c>, ...) where '-' becomes '_'. We
    /// rename both, but deliberately leave the <c>.cpp</c>/<c>.rc</c> source filenames (e.g.
    /// <c>dashd-res.rc</c>, <c>bitcoin-cli.cpp</c>) untouched  -  autotools allows
    /// <c>mooncoind_SOURCES = ... dashd-res.rc</c>, so the existing source files still drive the
    /// renamed program. Dash's other programs (<c>dash-node</c>/<c>dash-wallet</c>/<c>dash-util</c>)
    /// are intentionally left alone: they are not part of the daemon/cli/tx triple and still build.
    /// </summary>
    /// <remarks>
    /// Renames BOTH the <c>bin_PROGRAMS</c> entries AND every line-leading per-program automake
    /// variable for the daemon/cli/tx triple (prefix-based, any suffix) via
    /// <see cref="MakefileProgramRenamer"/>, so the build emits a coin-named daemon (not <c>dashd</c>).
    /// Dash's other programs (<c>dash-node</c>/<c>dash-wallet</c>/<c>dash-util</c>) are intentionally
    /// left alone: they are not part of the triple and their variable prefixes differ.
    /// </remarks>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileAmRel.Replace('/', Path.DirectorySeparatorChar));
        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "dash", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "x11",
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
                ["algorithm"] = "x11",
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
        sb.Append("Generated by Forge from Dash ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (X11 `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet/devnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine("Masternode collateral is left at the Dash default (1000 COIN), enforced via DIP3/ProTx  -  not a chainparams constant.");
        sb.AppendLine();
        sb.AppendLine("Dash has FOUR networks (main/testnet/devnet/regtest); devnet reuses the testnet identity. Dash has no SegWit bech32 HRP.");

        if (spec.Economics is not null || spec.Difficulty is not null || spec.Checkpointing is not null
            || spec.Masternode?.RewardSplit is not null)
        {
            sb.AppendLine();
            sb.AppendLine("## Recipe overrides");

            if (spec.Masternode?.RewardSplit is { } rs)
            {
                sb.Append("- Reward split: miner ").Append(rs.MinerPercent.ToString(CultureInfo.InvariantCulture))
                  .Append("% / governance ").Append(rs.GovernancePercent.ToString(CultureInfo.InvariantCulture))
                  .Append("% / masternode ").Append(rs.MasternodePercent.ToString(CultureInfo.InvariantCulture))
                  .AppendLine("% (patched in src/validation.cpp).");
                sb.AppendLine("  - Caveat: the split applies on the v20 (DEPLOYMENT_V20) reward path; ensure v20 activates at/near genesis for the split to take effect from launch.");
            }

            if (spec.Economics?.BlockTargetSpacingSeconds is int spacing)
            {
                sb.Append("- Block spacing: ").Append(spacing.ToString(CultureInfo.InvariantCulture)).AppendLine(" s (all networks)");
            }

            if (spec.Economics?.SubsidyHalvingIntervalBlocks is int halvingInterval)
            {
                sb.Append("- Subsidy halving interval: ").Append(halvingInterval.ToString(CultureInfo.InvariantCulture)).AppendLine(" blocks (all networks)");
            }

            if (spec.Difficulty?.PowTargetTimespanSeconds is int timespan)
            {
                sb.Append("- PoW target timespan: ").Append(timespan.ToString(CultureInfo.InvariantCulture)).AppendLine(" s (all networks)");
            }

            if (spec.Difficulty?.AllowMinDifficultyBlocks is bool allowMin)
            {
                sb.Append("- fPowAllowMinDifficultyBlocks: ").AppendLine(allowMin ? "true" : "false");
            }

            if (spec.Difficulty?.NoRetargeting is bool noRetarget)
            {
                sb.Append("- fPowNoRetargeting: ").AppendLine(noRetarget ? "true" : "false");
            }

            if (spec.Checkpointing?.Static is { Count: > 0 } cps)
            {
                sb.Append("- Static checkpoints: ").Append(cps.Count.ToString(CultureInfo.InvariantCulture)).AppendLine(" (all networks)");
            }

            sb.AppendLine();
            sb.AppendLine("### Skipped knobs (not applicable to Dash v23.1.3)");
            sb.AppendLine("- `economics.initialBlockRewardSatoshis`: Dash uses a difficulty-based smooth-decay subsidy (no single initial-reward literal in GetBlockSubsidy). Skipped.");
            sb.AppendLine("- `economics.maxMoneySatoshis`: Dash derives MAX_MONEY from a compile-time constant unrelated to chainparams. Skipped.");
            sb.AppendLine("- `checkpointing.maxReorgDepth`: `nMaxReorganizationDepth` does not exist in Dash v23.1.3 consensus params. Skipped.");
        }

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
