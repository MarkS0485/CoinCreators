using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CoinCreators.Core;
using CoinCreators.Generators.Common;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Masternode;

/// <summary>
/// Generates a Syscoin (v4.4.0) Masternode clone. Syscoin is Bitcoin Core 0.21-0.22 lineage with a
/// Dash-style masternode/governance layer plus inherited NEVM/EVM + PoDA features (no genesis work).
/// Its genesis PoW is SHA-256d (merge-mined with Bitcoin), so — like Dash — this generator copies the
/// base tree, rewrites the chain-identity values in <c>src/chainparams.cpp</c> per network (timestamp,
/// genesis output pubkey, magic, port, base58 prefixes, bech32 HRP, genesis reward) and uses
/// <see cref="GenesisH0"/> to replace every genesis-hash assert with a self-mining loop so the daemon
/// mines its own SHA-256d genesis on first start (the compile-and-mine route — lowest risk, reuses the
/// proven Dash path). SHA-256d <i>could</i> be managed-mined in C#, but compile-and-mine avoids having
/// to reproduce Syscoin's exact coinbase/merkle byte-for-byte. The result carries an empty genesis
/// dictionary; the real constants are emitted by the daemon on the build box (GENESISMINE line).
/// </summary>
/// <remarks>
/// Syscoin v4.4.0 defines FOUR network classes in <c>src/chainparams.cpp</c>: <c>CMainParams</c>,
/// <c>CTestNetParams</c>, <c>CSigNetParams</c> (signet) and <c>CRegTestParams</c>. The recipe supplies
/// only the three canonical networks (main/testnet/regtest); the signet identity is intentionally left
/// untouched (its magic is derived from the signet challenge hash via <c>memcpy</c>, not literal
/// <c>pchMessageStart[i]=</c> assignments, and it has no recipe entry). Signet still compiles because
/// the <see cref="GenesisH0"/> pass rewrites EVERY genesis-hash assert in the file — including signet's —
/// so signet also self-mines a fresh genesis.
///
/// Unlike Dash, Syscoin has NO <c>nMasternodePaymentsStartBlock</c> constant: superblock/governance
/// starts already sit at height 1 (<c>nSuperblockStartBlock = 1</c> in every network), and masternode
/// payments are enforced through the Evo/DIP3 ProTx layer (EvoDB), not a single chainparams height. So
/// no masternode-start anchor is patched — a fresh chain works as shipped. Masternode collateral is
/// likewise left at the Syscoin default (enforced via DIP3/ProTx, not a chainparams literal).
/// </remarks>
public sealed class SyscoinMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"The Times 03/Jan/2009 Chancellor on brink of second bailout for banks\"";

    private const string OrigGenesisOutputHex =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    // Exact anchor strings from Syscoin v4.4.0 src/chainparams.cpp (per-network, verified by inspection
    // at base commit 2d2fd54e3fd4425b66c91ebccb43395105837642). These appear in main/testnet/regtest.
    private const string OrigPowTargetSpacing = "consensus.nPowTargetSpacing = 2.5 * 60; // Syscoin: 2.5 minute";

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Syscoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Syscoin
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + bech32 HRP patched; SHA-256d genesis self-mining injected (compile-and-mine)"));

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
            origMagic: [0xce, 0xe2, 0xca, 0xff], origPort: 8369,
            origGenesisCall: "genesis = CreateGenesisBlock(1559520000, 1372898, 0x1e0fffff, 1, 50 * COIN);",
            origBech32: "sys", origAllowMinDiff: "false", origNoRetargeting: "false",
            origFixedSeeds: "chainparams_seed_main",
            economics: spec.Economics, difficulty: spec.Difficulty, checkpointing: spec.Checkpointing);

        c = PatchNetwork(c, "class CTestNetParams", testnet, spec.GenesisRewardSatoshis,
            origMagic: [0xce, 0xe2, 0xca, 0xfe], origPort: 18369,
            origGenesisCall: "genesis = CreateGenesisBlock(1576000000, 297648, 0x1e0fffff, 1, 50 * COIN);",
            origBech32: "tsys", origAllowMinDiff: "true", origNoRetargeting: "false",
            origFixedSeeds: null,
            economics: spec.Economics, difficulty: spec.Difficulty, checkpointing: spec.Checkpointing);

        // Regtest already ships fPowNoRetargeting = true and 0x207fffff. Its bech32 HRP is "bcrt"
        // (Bitcoin-style), not "tsys".
        c = PatchNetwork(c, "class CRegTestParams", regtest, spec.GenesisRewardSatoshis,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 18444,
            origGenesisCall: "genesis = CreateGenesisBlock(1553040331, 3, 0x207fffff, 1, 50 * COIN);",
            origBech32: "bcrt", origAllowMinDiff: "true", origNoRetargeting: "true",
            origFixedSeeds: null,
            economics: spec.Economics, difficulty: spec.Difficulty, checkpointing: spec.Checkpointing);

        // Let the daemon mine its own SHA-256d genesis for EVERY network (every `assert(consensus.
        // hashGenesisBlock == uint256S("0x..."))` becomes a self-mining loop; merkle asserts are
        // dropped). This also covers signet, which keeps its identity but self-mines its genesis.
        // Syscoin uses `#include <chainparams.h>` (angle brackets), so GenesisH0 auto-adds <cstdio>.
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

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall, string origBech32,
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

        // base58 prefixes. Syscoin writes `std::vector<unsigned char>(1,N)` (no space after the comma);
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

        // bech32 HRP (Syscoin has SegWit; Dash did not). Patch only when the recipe supplies one.
        if (!string.IsNullOrEmpty(net.Bech32Hrp))
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"bech32_hrp = \"{origBech32}\";",
                $"bech32_hrp = \"{net.Bech32Hrp}\";");
        }

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND
        // its DNS seeds, then add the configured ones. Only main passes a fixed-seeds anchor;
        // testnet/signet/regtest already clear their seeds and are left untouched.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<uint8_t>(std::begin({origFixedSeeds}), std::end({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: false));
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
        if (economics?.SubsidyHalvingIntervalBlocks is int halvingInterval)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nSubsidyHalvingInterval\s*=\s*\d+;[^\n]*",
                $"consensus.nSubsidyHalvingInterval = {halvingInterval.ToString(CultureInfo.InvariantCulture)};");
        }

        // --- Optional difficulty knobs (applied only when recipe field is non-null) ---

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

        // static checkpoints -> replace the checkpointData inner map. Syscoin (Bitcoin 0.21-0.22
        // lineage) writes `checkpointData = { { ... } };`. Match from `checkpointData =` through the
        // two nested closing braces (inner map close + outer struct-init close).
        if (checkpointing?.Static is { Count: > 0 } staticCheckpoints)
        {
            var sb = new StringBuilder();
            foreach (CheckpointSpec cp in staticCheckpoints)
            {
                sb.Append("                {").Append(cp.Height.ToString(CultureInfo.InvariantCulture))
                  .Append(", uint256S(\"0x").Append(cp.Hash).AppendLine("\")},");
            }

            string entries = sb.ToString().TrimEnd('\n', '\r');

            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"checkpointData\s*=\s*(?:\(CCheckpointData\)\s*)?\{[\s\S]*?\}\s*\}",
                $"checkpointData = {{\n            {{\n{entries}\n            }}}}");
        }

        return c;
    }

    /// <summary>
    /// Renames the autotools program triple (<c>syscoind</c>/<c>syscoin-cli</c>/<c>syscoin-tx</c>) to
    /// the coin branding. As with Dash, the per-program automake variables (<c>syscoind_SOURCES</c>,
    /// <c>syscoin_cli_LDADD</c>, …) are renamed alongside the <c>bin_PROGRAMS</c> entries; the
    /// <c>.cpp</c>/<c>.rc</c> source filenames on the RHS are left untouched, so the renamed program
    /// still builds from the existing sources. Syscoin's other programs
    /// (<c>syscoin-node</c>/<c>syscoin-wallet</c>/<c>syscoin-util</c>/<c>syscoin-chainstate</c>) are
    /// intentionally left alone — they are not part of the daemon/cli/tx triple and still build.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileAmRel.Replace('/', Path.DirectorySeparatorChar));
        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "syscoin", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "sha256d",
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
                ["algorithm"] = "sha256d",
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
        sb.Append("Generated by CoinCreators from Syscoin ").Append(spec.BaseVersion)
            .Append(" — Masternode chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (compile-and-mine via GenesisH0): the");
        sb.AppendLine("daemon self-mines its own SHA-256d genesis on first start so we don't have to reproduce");
        sb.AppendLine("Syscoin's exact coinbase byte-for-byte. On first start each network prints a `GENESISMINE`");
        sb.AppendLine("line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Masternodes/governance: Syscoin has no `nMasternodePaymentsStartBlock` — superblock/");
        sb.AppendLine("governance already start at height 1 and masternode payments are enforced via the Evo/DIP3");
        sb.AppendLine("ProTx layer (EvoDB), not a chainparams height. Collateral is left at the Syscoin default.");
        sb.AppendLine();
        sb.AppendLine("Syscoin has FOUR networks (main/testnet/signet/regtest); the recipe drives main/testnet/");
        sb.AppendLine("regtest. Signet keeps its identity (magic derived from the signet challenge) but also");
        sb.AppendLine("self-mines its genesis. NEVM/EVM + PoDA are inherited features requiring no genesis work.");

        if (spec.Economics is not null || spec.Difficulty is not null || spec.Checkpointing is not null)
        {
            sb.AppendLine();
            sb.AppendLine("## Recipe overrides");

            if (spec.Economics?.BlockTargetSpacingSeconds is int spacing)
            {
                sb.Append("- Block spacing: ").Append(spacing.ToString(CultureInfo.InvariantCulture)).AppendLine(" s (all patched networks)");
            }

            if (spec.Economics?.SubsidyHalvingIntervalBlocks is int halvingInterval)
            {
                sb.Append("- Subsidy halving interval: ").Append(halvingInterval.ToString(CultureInfo.InvariantCulture)).AppendLine(" blocks (all patched networks)");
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
                sb.Append("- Static checkpoints: ").Append(cps.Count.ToString(CultureInfo.InvariantCulture)).AppendLine(" (all patched networks)");
            }

            sb.AppendLine();
            sb.AppendLine("### Skipped knobs (not patched for Syscoin v4.4.0)");
            sb.AppendLine("- `difficulty.powTargetTimespanSeconds`: Syscoin's `nPowTargetTimespan` differs per network");
            sb.AppendLine("  (6h main/test/regtest, 2 weeks signet); left at the base value. Skipped.");
            sb.AppendLine("- `economics.initialBlockRewardSatoshis` / `maxMoneySatoshis`: Syscoin derives these from");
            sb.AppendLine("  seniority-based subsidy logic, not a single chainparams literal. Skipped.");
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
            sb.Append("- bech32 hrp: ").AppendLine(string.IsNullOrEmpty(net.Bech32Hrp) ? "(base default)" : net.Bech32Hrp);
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
