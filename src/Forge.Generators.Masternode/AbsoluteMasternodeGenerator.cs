using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates an Absolute (ABS) Masternode clone. Absolute is a Dash-0.14-lineage chain (DIP3/LLMQ)
/// whose block <c>GetHash()</c> is <b>lyra2rev2</b>, not SHA-256d, so the genesis cannot be mined in
/// managed C#. As with <see cref="DashMasternodeGenerator"/>, this generator copies the base tree,
/// rewrites the chain identity in <c>src/chainparams.cpp</c> (timestamp, genesis output pubkey, magic
/// bytes, P2P port, base58 prefixes, genesis reward, masternode-payment start height) per network, and
/// uses <see cref="GenesisH0"/> to turn every genesis-hash assert into a self-mining loop so the daemon
/// mines its own lyra2rev2 genesis on first start. The result carries an empty genesis dictionary; the
/// real constants are emitted by the daemon on the build box (read the <c>GENESISMINE</c> line from
/// stderr).
/// </summary>
/// <remarks>
/// <para>Absolute defines FOUR network classes in <c>src/chainparams.cpp</c>: <c>CMainParams</c>,
/// <c>CTestNetParams</c>, <c>CDevNetParams</c>, <c>CRegTestParams</c>. The recipe supplies only the
/// three canonical networks (main/testnet/regtest); Absolute's extra devnet reuses the testnet
/// identity (as Dash does). Absolute has NO SegWit <c>bech32_hrp</c>, so no HRP is patched.</para>
/// <para>Two base-specific quirks vs. Dash:
/// <list type="bullet">
/// <item>Absolute includes chainparams with the quote form <c>#include "chainparams.h"</c> (NOT angle
/// brackets), so <see cref="GenesisH0"/>'s built-in <c>&lt;cstdio&gt;</c>/<c>&lt;arith_uint256.h&gt;</c>
/// guards (which key off the angle-bracket include) are no-ops here. This generator therefore inserts
/// both includes explicitly after the quote-form include so the injected mining loop's <c>fprintf</c>
/// and <c>arith_uint256</c>/<c>UintToArith256</c> compile.</item>
/// <item>SECRET_KEY is alignment-padded before the '=' (<c>SECRET_KEY] =     std::vector</c>), and
/// base58 values are written as plain literals <c>(1,N)</c> (no space after the comma), so the regex
/// replacements tolerate the spacing exactly as on Dash.</item>
/// </list></para>
/// <para>Masternode collateral is enforced through DIP3/ProTx (EvoDB), not a single chainparams
/// constant, so it is intentionally NOT patched  -  the Absolute default is fine for a demo.</para>
/// </remarks>
public sealed class AbsoluteMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"2/12/2018 Coindesk - IMF Chief Lagarde: Global Cryptocurrency Regulation Is Inevitable\"";

    private const string OrigGenesisOutputHex =
        "0474f442759ab0f44e4be5d224c95675b477388a830201131ac883bfadb4ab5852aa32373678c5b501f4742f365ffd8494d69d15fd805a4e0e6ffc4706106d99b8";

    // Absolute's CTestNetParams carries a `/* old ... */` block of dead genesis code (a prior testnet
    // reset) holding its own genesis-hash and merkle asserts. GenesisH0's regexes match asserts
    // anywhere in the file, so the merkle-assert rewrite would emit `/* merkle assert removed ... */`
    // INSIDE this comment, whose injected `*/` closes the `/* old` comment early and leaves the
    // block's original `*/` as a stray live token (`error: expected primary-expression before '/'`).
    // Strip the whole dead block before injecting mining loops so only the live asserts are rewritten.
    // The literal is the exact upstream text at the pinned commit (LF endings, 8-space indent); it must
    // appear exactly once, so ReplaceGlobalOnce fails loud if upstream ever drifts.
    private const string OrigDeadTestnetGenesisBlock =
        "/* old\n"
        + "        genesis = CreateGenesisBlock(1518597800, 519328, 0x1e0ffff0, 1, 30 * COIN);\n"
        + "        assert(consensus.hashGenesisBlock == uint256S(\"0x0000e585b5b736b3a33ae8999fa2d63e036fb42e56ea5b6e5eacf3b473dd4e6\"));\n"
        + "        assert(genesis.hashMerkleRoot == uint256S(\"0x12844a9cbf517654e272975506ab56af4d5c8dde0332a0ee48ba159c72daae03\"));\n"
        + "*/\n";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. Absolute ships
    // 500 (main) / 300 (testnet) / 4010 (devnet) / 240 (regtest); regtest already low, so left untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Absolute;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Absolute;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + masternode params patched; lyra2rev2 genesis self-mining injected"));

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

        // Two global edits to the shared genesis helper (pszTimestamp + genesis output pubkey hex).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisOutputHex, spec.Identity.GenesisPubKeyHex);

        // Remove the dead `/* old ... */` testnet genesis block BEFORE GenesisH0 runs. Its buried merkle
        // assert would otherwise be rewritten to a `/* ... */` comment whose `*/` closes the `/* old`
        // comment early, stranding the block's trailing `*/` as a stray token that fails to compile.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigDeadTestnetGenesisBlock, string.Empty);

        long reward = spec.GenesisRewardSatoshis;

        NetworkSpec main = spec.Networks["main"];
        NetworkSpec testnet = spec.Networks["testnet"];
        NetworkSpec regtest = spec.Networks["regtest"];

        c = PatchNetwork(c, "class CMainParams", main, reward,
            origMagic: [0xcd, 0xfb, 0x64, 0x43], origPort: 18888,
            origGenesisCall: "genesis = CreateGenesisBlock(1518598800, 1399438, 0x1e0ffff0, 1, 30 * COIN);",
            origMasternodeStart: "500", origFixedSeeds: "pnSeed6_main",
            economics: spec.Economics, difficulty: spec.Difficulty);

        c = PatchNetwork(c, "class CTestNetParams", testnet, reward,
            origMagic: [0xdb, 0xfd, 0x19, 0x66], origPort: 17777,
            origGenesisCall: "genesis = CreateGenesisBlock(1518598800, 1399438, 0x1e0ffff0, 1, 30 * COIN);",
            origMasternodeStart: "300", origFixedSeeds: "pnSeed6_test",
            economics: spec.Economics, difficulty: spec.Difficulty);

        // Absolute's extra devnet has no recipe entry: reuse the testnet identity values. Devnet ships
        // a Dash-style 50 * COIN genesis reward and clears its seeds, so no fixed-seeds anchor is patched.
        c = PatchNetwork(c, "class CDevNetParams", testnet, reward,
            origMagic: [0xce, 0xe2, 0xca, 0xff], origPort: 19999,
            origGenesisCall: "genesis = CreateGenesisBlock(1417713337, 1096447, 0x207fffff, 1, 50 * COIN);",
            origMasternodeStart: "4010", origFixedSeeds: null,
            economics: spec.Economics, difficulty: spec.Difficulty);

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so its anchor is null and left
        // untouched. Regtest also clears its seeds, so no fixed-seeds anchor is patched here.
        c = PatchNetwork(c, "class CRegTestParams", regtest, reward,
            origMagic: [0xf5, 0x9b, 0xc5, 0x43], origPort: 16666,
            origGenesisCall: "genesis = CreateGenesisBlock(1518596800, 2542998, 0x1e0ffff0, 1, 30 * COIN);",
            origMasternodeStart: null, origFixedSeeds: null,
            economics: spec.Economics, difficulty: spec.Difficulty);

        // Let the daemon mine its own lyra2rev2 genesis for every network (every `assert(consensus.
        // hashGenesisBlock == uint256S("0x..."))` becomes a self-mining loop; merkle asserts are
        // dropped). Both hash and merkle asserts carry the 0x prefix, matching GenesisH0's regexes.
        (c, _) = GenesisH0.InjectMiningLoops(c);

        // Absolute uses the QUOTE include form `#include "chainparams.h"`, so GenesisH0's auto-guards
        // (which target the angle-bracket form `#include <chainparams.h>`) do not fire. Insert both
        // includes the injected mining loop needs (fprintf -> <cstdio>; arith_uint256/UintToArith256 ->
        // <arith_uint256.h>) explicitly after the quote-form include. Guarded so they are no-ops if the
        // include form ever drifts to angle brackets (GenesisH0 would then have already added them).
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(
                c,
                "#include \"chainparams.h\"",
                "#include \"chainparams.h\"\n#include <cstdio>");
        }

        if (!c.Contains("#include <arith_uint256.h>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(
                c,
                "#include <cstdio>",
                "#include <cstdio>\n#include <arith_uint256.h>");
        }

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall,
        string? origMasternodeStart, string? origFixedSeeds,
        EconomicsSpec? economics, DifficultySpec? difficulty)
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

        // base58 prefixes. Absolute writes `std::vector<unsigned char>(1,N)` (no space after the comma);
        // SECRET_KEY is alignment-padded before the '=', so the regex tolerates the spacing (like Dash).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. Absolute uses the Dash-0.14 SeedSpec6 two-arg array
        // form. Only main/testnet pass a fixed-seeds anchor; devnet/regtest already clear seeds.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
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
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nPowTargetSpacing\s*=\s*[^;]+;[^\n]*",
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

        // powTargetTimespanSeconds -> consensus.nPowTargetTimespan
        if (difficulty?.PowTargetTimespanSeconds is int timespan)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nPowTargetTimespan\s*=\s*[^;]+;[^\n]*",
                $"consensus.nPowTargetTimespan = {timespan.ToString(CultureInfo.InvariantCulture)}; // recipe override");
        }

        // allowMinDifficultyBlocks -> consensus.fPowAllowMinDifficultyBlocks
        if (difficulty?.AllowMinDifficultyBlocks is bool allowMin)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.fPowAllowMinDifficultyBlocks\s*=\s*(?:true|false);",
                $"consensus.fPowAllowMinDifficultyBlocks = {(allowMin ? "true" : "false")};");
        }

        // noRetargeting -> consensus.fPowNoRetargeting
        if (difficulty?.NoRetargeting is bool noRetarget)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.fPowNoRetargeting\s*=\s*(?:true|false);",
                $"consensus.fPowNoRetargeting = {(noRetarget ? "true" : "false")};");
        }

        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>absoluted</c>/<c>absolute-cli</c>/<c>absolute-tx</c>) to
    /// the coin branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c> entries
    /// and the matching per-program automake variable prefixes). Any other <c>absolute-*</c> programs
    /// sharing the prefix are renamed alongside the triple, which is fine  -  they still build from their
    /// existing source files.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileAmRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "absolute", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "lyra2rev2",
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
                ["algorithm"] = "lyra2rev2",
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
        sb.Append("Generated by Forge from Absolute ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (lyra2rev2 `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet/devnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine("Masternode collateral is left at the Absolute default, enforced via DIP3/ProTx  -  not a chainparams constant.");
        sb.AppendLine();
        sb.AppendLine("Absolute has FOUR networks (main/testnet/devnet/regtest); devnet reuses the testnet identity. Absolute has no SegWit bech32 HRP.");
        sb.AppendLine();
        sb.AppendLine("Quirk: Absolute uses `#include \"chainparams.h\"` (quote form), so the generator inserts `<cstdio>` and `<arith_uint256.h>` explicitly for the injected mining loop.");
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
