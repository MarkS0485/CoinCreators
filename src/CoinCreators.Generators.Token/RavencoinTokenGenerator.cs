using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CoinCreators.Core;
using CoinCreators.Generators.Common;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Token;

/// <summary>
/// Generates a Ravencoin (v4.6.1) asset/token-layer clone. Ravencoin's block <c>GetHash()</c> is
/// X16R, not SHA-256d, so the genesis block cannot be mined in managed C#. Instead this generator
/// rewrites every genesis-hash assert in <c>src/chainparams.cpp</c> into a mining loop
/// (<see cref="GenesisH0"/>) so the <i>daemon mines its own X16R genesis on the build box</i>, then
/// patches the chain identity (coinbase message, output pubkey, network magic, P2P port, base58
/// address prefixes, block reward) and lowers the asset-activation height so assets are usable on a
/// fresh chain almost immediately.
/// </summary>
/// <remarks>
/// <para>Ravencoin is an autotools project: chain parameters live in <c>src/chainparams.cpp</c> (not
/// <c>src/kernel/</c>), it has no bech32 HRP, and binaries are named <c>ravend</c>/<c>raven-cli</c>/
/// <c>raven-tx</c> in <c>src/Makefile.am</c>. The defining feature it adds over Bitcoin is the asset
/// layer, gated by <c>nAssetActivationHeight</c>.</para>
/// <para>Optional recipe knobs — applied only when the corresponding recipe field is non-null:
/// <list type="bullet">
/// <item><c>economics.blockTargetSpacingSeconds</c> → <c>consensus.nPowTargetSpacing</c> per network.</item>
/// <item><c>economics.subsidyHalvingIntervalBlocks</c> → <c>consensus.nSubsidyHalvingInterval</c> per network.</item>
/// <item><c>economics.initialBlockRewardSatoshis</c> → <c>CAmount nSubsidy</c> base literal in <c>src/validation.cpp</c>.</item>
/// <item><c>difficulty.powTargetTimespanSeconds</c> → <c>consensus.nPowTargetTimespan</c> per network.</item>
/// <item><c>difficulty.allowMinDifficultyBlocks</c> → <c>consensus.fPowAllowMinDifficultyBlocks</c> per network.</item>
/// <item><c>difficulty.noRetargeting</c> → <c>consensus.fPowNoRetargeting</c> per network.</item>
/// <item><c>checkpointing.static</c> → replaces the <c>checkpointData</c> map per network.</item>
/// </list>
/// Skipped: <c>economics.maxMoneySatoshis</c> (Ravencoin v4.6.1 derives MAX_MONEY from a constant
/// in <c>amount.h</c>, not a consensus field); <c>checkpointing.maxReorgDepth</c> (Ravencoin exposes
/// <c>nMaxReorganizationDepth</c> on the chain-params object, not in the consensus struct, and it is
/// only present in mainnet/testnet — not patched here to keep the change self-contained).
/// </para>
/// </remarks>
public sealed class RavencoinTokenGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string ValidationRel = "src/validation.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // The shared 2-arg CreateGenesisBlock helper (one global edit each).
    private const string OrigPszTimestamp =
        "\"The Times 03/Jan/2018 Bitcoin is name of the game for new generation of firms\"";
    private const string OrigGenesisPubKey =
        "\"04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f\"";

    public CoinFamily Family => CoinFamily.Token;

    public BaseChain Base => BaseChain.Ravencoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Ravencoin
            && string.Equals(spec.Algorithm, "x16r", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + asset activation + daemon-mined genesis"));

            PatchValidation(spec, context.OutputPath, files);

            PatchBinaryNames(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (x16r, daemon-mined)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the build box (X16R), not in C#: no constants to return.
            return new GenerationResult(
                true, files, [], new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
        catch (PatchAnchorException ex)
        {
            return new GenerationResult(
                false, files, [Diagnostic.Error("patch", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
        catch (InvalidOperationException ex)
        {
            // GenesisH0 throws this when no genesis asserts are found (wrong base / already patched).
            return new GenerationResult(
                false, files, [Diagnostic.Error("genesis", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void PatchChainParams(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // 1. Shared genesis-helper literals (global, exactly once each).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisPubKey, CppString(spec.Identity.GenesisPubKeyHex));

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network identity. Ravencoin has NO bech32 HRP, so it is skipped (documented).
        //    Asset-activation height is lowered so assets are usable on a fresh chain.
        // Magic-byte literals are passed as the EXACT source hex strings (Ravencoin mixes upper/lower
        // case across networks), since the patch engine matches the literal text, not a byte value.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward, spec,
            origMagic: ["52", "41", "56", "4e"],
            origPort: 8767,
            origAssetActivationHeight: 435456,
            origAllowMinDifficultyBlocks: false,
            origNoRetargeting: false,
            origFixedSeedsSymbol: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward, spec,
            origMagic: ["52", "56", "4E", "54"],
            origPort: 18770,
            origAssetActivationHeight: 6048,
            origAllowMinDifficultyBlocks: true,
            origNoRetargeting: false,
            origFixedSeedsSymbol: "pnSeed6_test");

        // Regtest already activates assets at height 0, so there is nothing to lower there.
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward, spec,
            origMagic: ["43", "52", "4F", "57"],
            origPort: 18444,
            origAssetActivationHeight: null,
            origAllowMinDifficultyBlocks: true,
            origNoRetargeting: true,
            origFixedSeedsSymbol: null);

        // 3. Genesis: let the daemon mine its own X16R genesis for every network.
        //    GenesisH0 expects the canonical `uint256S("0x<hash>")` assert form; Ravencoin's source
        //    is inconsistent (mainnet omits 0x; regtest has a stray trailing space), so normalise
        //    each assert first — region-scoped and fail-loud — then inject the mining loops.
        c = NormaliseGenesisAsserts(c);
        c = EnsureCstdioInclude(c);
        // Ravencoin's GetHash() returns KAWPOW unless nTime < nKAWPOWActivationTime, but that global
        // is set later in the chainparams constructor than our injected loop runs — at mine time it is
        // still 0, so the genesis would be mined with KAWPOW then validated with X16R (mismatch, the
        // daemon rejects its own genesis). Force it high before the loop so the genesis is mined — and
        // accepted at runtime — with X16R consistently.
        (c, _) = GenesisH0.InjectMiningLoops(c, loopPreamble: "nKAWPOWActivationTime = 0xFFFFFFFFu;");

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Patches <c>src/validation.cpp</c> when <c>economics.initialBlockRewardSatoshis</c> is set.
    /// Replaces the <c>CAmount nSubsidy = 5000 * COIN;</c> base literal with the recipe value so
    /// <c>GetBlockSubsidy</c> returns the correct initial reward for all heights. No-op when the
    /// file is absent (e.g. a test base tree that carries only chainparams.cpp).
    /// </summary>
    private static void PatchValidation(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        if (spec.Economics?.InitialBlockRewardSatoshis is not long initialReward)
        {
            return;
        }

        string path = Path.Combine(outRoot, ValidationRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string v = File.ReadAllText(path);

        // Anchor: the exact literal in GetBlockSubsidy (Ravencoin v4.6.1, line 1329).
        // Using a regex so the replacement survives minor whitespace variation.
        v = PatchSetEngine.ReplaceInRegionRegex(v, "GetBlockSubsidy",
            @"CAmount nSubsidy = 5000 \* COIN;",
            $"CAmount nSubsidy = {initialReward.ToString(CultureInfo.InvariantCulture)}; // initial subsidy (satoshis, set by CoinCreators recipe)");

        File.WriteAllText(path, v);
        files.Add(new GeneratedFile(ValidationRel, "GetBlockSubsidy base reward replaced"));
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward, CoinSpec spec,
        string[] origMagic, int origPort,
        int? origAssetActivationHeight,
        bool origAllowMinDifficultyBlocks,
        bool origNoRetargeting,
        string? origFixedSeedsSymbol)
    {
        // Magic bytes. origMagic carries the source's exact hex text (its case varies per network).
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        // P2P port.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND
        // its DNS seeds, then add the configured ones. Ravencoin's fixed seeds are SeedSpec6 arrays
        // (pnSeed6_*), and vSeeds uses the two-arg emplace_back form. Only main/testnet pass a
        // symbol; regtest has no fixed-seeds assignment and is left untouched.
        if (origFixedSeedsSymbol is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeedsSymbol}, {origFixedSeedsSymbol} + ARRAYLEN({origFixedSeedsSymbol}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // base58 address prefixes (regex tolerates the alignment spacing before the value).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Block reward (the `5000 * COIN` literal inside this network's CreateGenesisBlock call).
        // Reward is expressed in satoshis in the recipe; emit it as a raw satoshi literal so the
        // value is exact regardless of COIN. The mining loop ignores the nonce, so we keep whatever
        // nonce/time the source had — only the reward changes here.
        // Anchor on the start of a real (non-commented) line so the commented-out genesis-search
        // loops that also contain `5000 * COIN` are not matched.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"(?m)^([ \t]*genesis = CreateGenesisBlock\([^;]*?,\s*)5000 \* COIN(\);)",
            $"${{1}}{reward.ToString(CultureInfo.InvariantCulture)}${{2}}");

        // Asset activation height: drop it low so assets work on a fresh chain.
        if (origAssetActivationHeight is int origHeight)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"nAssetActivationHeight = {origHeight.ToString(CultureInfo.InvariantCulture)}; // Asset activated block height",
                "nAssetActivationHeight = 10; // Asset activated block height (lowered by CoinCreators for a fresh chain)");
        }

        // --- Optional recipe knobs (only applied when non-null) ---

        // economics.subsidyHalvingIntervalBlocks -> consensus.nSubsidyHalvingInterval
        if (spec.Economics?.SubsidyHalvingIntervalBlocks is int halvingInterval)
        {
            // Regex tolerates the optional trailing comment in the real Ravencoin source
            // ("//~ 4 yrs at 1 min block time") which is absent from simplified fixtures.
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nSubsidyHalvingInterval = \d+;[^\n]*",
                $"consensus.nSubsidyHalvingInterval = {halvingInterval.ToString(CultureInfo.InvariantCulture)};");
        }

        // difficulty.powTargetTimespanSeconds -> consensus.nPowTargetTimespan
        if (spec.Difficulty?.PowTargetTimespanSeconds is int timespan)
        {
            // Regex tolerates the "// 1.4 days" inline comment and the compound expression (2016 * 60).
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nPowTargetTimespan = [^\n]+;[^\n]*",
                $"consensus.nPowTargetTimespan = {timespan.ToString(CultureInfo.InvariantCulture)};");
        }

        // economics.blockTargetSpacingSeconds -> consensus.nPowTargetSpacing
        if (spec.Economics?.BlockTargetSpacingSeconds is int spacing)
        {
            // Ravencoin's source uses `1 * 60` rather than just `60`; the regex matches both forms.
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nPowTargetSpacing = [^\n]+;[^\n]*",
                $"consensus.nPowTargetSpacing = {spacing.ToString(CultureInfo.InvariantCulture)};");
        }

        // difficulty.allowMinDifficultyBlocks -> consensus.fPowAllowMinDifficultyBlocks
        // NOTE: mainnet in Ravencoin v4.6.1 uses a TAB indent on this line while surrounding lines
        // use spaces — the regex uses [\t ]* to handle both cases without disturbing the indent.
        if (spec.Difficulty?.AllowMinDifficultyBlocks is bool allowMin)
        {
            string origVal = origAllowMinDifficultyBlocks ? "true" : "false";
            string newVal = allowMin ? "true" : "false";
            if (origVal != newVal)
            {
                c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                    $@"([\t ]*)consensus\.fPowAllowMinDifficultyBlocks = {origVal};[^\n]*",
                    $"${{1}}consensus.fPowAllowMinDifficultyBlocks = {newVal};");
            }
        }

        // difficulty.noRetargeting -> consensus.fPowNoRetargeting
        if (spec.Difficulty?.NoRetargeting is bool noRetarget)
        {
            string origVal = origNoRetargeting ? "true" : "false";
            string newVal = noRetarget ? "true" : "false";
            if (origVal != newVal)
            {
                c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                    $@"consensus\.fPowNoRetargeting = {origVal};[^\n]*",
                    $"consensus.fPowNoRetargeting = {newVal};");
            }
        }

        // checkpointing.static -> checkpointData map for this network.
        // Regtest always gets an empty checkpoint block — static entries do not apply there.
        if (spec.Checkpointing?.Static is { Count: > 0 } checkpoints
            && !string.Equals(region, "class CRegTestParams", StringComparison.Ordinal))
        {
            c = PatchCheckpointData(c, region, checkpoints);
        }

        return c;
    }

    /// <summary>
    /// Replaces the <c>checkpointData = (CCheckpointData) { { ... } };</c> block in the given
    /// region with the recipe-supplied static checkpoint list.
    /// </summary>
    private static string PatchCheckpointData(
        string c, string region, IReadOnlyList<CheckpointSpec> checkpoints)
    {
        var rows = new StringBuilder();
        foreach (CheckpointSpec cp in checkpoints)
        {
            // Strip a leading "0x"/"0X" prefix if the recipe supplied one; keep all other digits
            // (including leading zeros — these are significant in block hash strings).
            string hash = cp.Hash.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? cp.Hash[2..]
                : cp.Hash;
            rows.Append("                { ")
                .Append(cp.Height.ToString(CultureInfo.InvariantCulture))
                .Append(", uint256S(\"0x")
                .Append(hash)
                .Append("\")},\n");
        }

        // Strip the trailing newline from the last row so the closing brace aligns cleanly.
        if (rows.Length > 0 && rows[^1] == '\n')
        {
            rows.Length--;
        }

        string replacement =
            "checkpointData = (CCheckpointData) {\n" +
            "            {\n" +
            rows +
            "\n            }\n" +
            "        }";

        // The regex matches the full block including its trailing semicolon.
        // [\s\S]*? is non-greedy to avoid crossing into a second block.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"checkpointData = \(CCheckpointData\) \{[\s\S]*?\};",
            replacement + ";");

        return c;
    }

    /// <summary>
    /// Rewrites the three Ravencoin genesis/merkle asserts into the canonical
    /// <c>uint256S("0x&lt;64-hex&gt;")</c> form <see cref="GenesisH0"/> matches. Ravencoin's source
    /// is inconsistent: mainnet omits the <c>0x</c> prefix and regtest carries a stray trailing
    /// space inside the literal. Region-scoped and fail-loud — if an anchor has drifted this throws
    /// rather than leaving a network un-mined (which would abort the daemon at startup).
    /// </summary>
    private static string NormaliseGenesisAsserts(string c)
    {
        // Mainnet: no 0x prefix on either assert.
        c = PatchSetEngine.ReplaceInRegion(c, "class CMainParams",
            "assert(consensus.hashGenesisBlock == uint256S(\"0000006b444bc2f2ffe627be9d9e7e7a0730000870ef6eb6da46c8eae389df90\"));",
            "assert(consensus.hashGenesisBlock == uint256S(\"0x0000006b444bc2f2ffe627be9d9e7e7a0730000870ef6eb6da46c8eae389df90\"));");
        c = PatchSetEngine.ReplaceInRegion(c, "class CMainParams",
            "assert(genesis.hashMerkleRoot == uint256S(\"28ff00a867739a352523808d301f504bc4547699398d70faf2266a8bae5f3516\"));",
            "assert(genesis.hashMerkleRoot == uint256S(\"0x28ff00a867739a352523808d301f504bc4547699398d70faf2266a8bae5f3516\"));");

        // Testnet merkle: no 0x prefix (the genesis-hash assert here is already canonical).
        c = PatchSetEngine.ReplaceInRegion(c, "class CTestNetParams",
            "assert(genesis.hashMerkleRoot == uint256S(\"28ff00a867739a352523808d301f504bc4547699398d70faf2266a8bae5f3516\"));",
            "assert(genesis.hashMerkleRoot == uint256S(\"0x28ff00a867739a352523808d301f504bc4547699398d70faf2266a8bae5f3516\"));");

        // Regtest genesis hash: stray trailing space inside the quotes breaks the hex regex.
        c = PatchSetEngine.ReplaceInRegion(c, "class CRegTestParams",
            "assert(consensus.hashGenesisBlock == uint256S(\"0x0b2c703dc93bb63a36c4e33b85be4855ddbca2ac951a7a0a29b8de0408200a3c \"));",
            "assert(consensus.hashGenesisBlock == uint256S(\"0x0b2c703dc93bb63a36c4e33b85be4855ddbca2ac951a7a0a29b8de0408200a3c\"));");

        return c;
    }

    /// <summary>
    /// Ensures <c>&lt;cstdio&gt;</c> is included for the mining loop's <c>fprintf</c>. Ravencoin uses
    /// the quote-include form <c>#include "chainparams.h"</c> (Bitcoin Core uses angle brackets), so
    /// <see cref="GenesisH0.InjectMiningLoops"/>'s own include-insertion does not fire here.
    /// </summary>
    private static string EnsureCstdioInclude(string c)
    {
        if (c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include \"chainparams.h\"",
            "#include \"chainparams.h\"\n#include <cstdio>");
    }

    /// <summary>
    /// Renames the output binaries from <c>ravend</c>/<c>raven-cli</c>/<c>raven-tx</c> to the coin's
    /// branding in the autotools <c>src/Makefile.am</c>. Only the <c>bin_PROGRAMS</c> entries and the
    /// matching automake target-variable prefixes are renamed; the right-hand-side source filenames
    /// (e.g. <c>ravend.cpp</c>) are left untouched so no files need moving on disk.
    /// </summary>
    /// <remarks>
    /// Renames BOTH the <c>bin_PROGRAMS</c> entries AND every line-leading per-program automake
    /// variable for the daemon/cli/tx triple (prefix-based, any suffix) via
    /// <see cref="MakefileProgramRenamer"/>, so the build emits a coin-named daemon (not <c>ravend</c>)
    /// rather than only renaming the <c>bin_PROGRAMS</c> entry while the per-program variables keep the
    /// old prefix. Ravencoin's <c>raven-wallet</c>/<c>raven-util</c>/<c>raven-gui</c> are left alone:
    /// their variable prefixes differ and the prefix match is anchored to the exact program prefix.
    /// </remarks>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "raven", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            root[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "x16r",
                ["minedBy"] = "daemon",
            };
        }

        string json = root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outRoot, "genesis-mining.json"), json + Environment.NewLine);
    }

    private static void WriteCoinMd(CoinSpec spec, string outRoot)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(spec.Identity.Name).Append(" (").Append(spec.Identity.Ticker).AppendLine(")");
        sb.AppendLine();
        sb.Append("Generated by CoinCreators from Ravencoin ").Append(spec.BaseVersion)
            .Append(" — asset/token layer, algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is mined by the daemon on first start (X16R `GetHash()` cannot be mined in C#).");
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Asset activation height lowered to 10 (main/testnet) so assets are usable on a fresh chain.");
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
            sb.Append("- address prefixes: pubkey ").Append(net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture))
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
