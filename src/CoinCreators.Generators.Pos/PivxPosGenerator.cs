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

    // Shared genesis-helper literals (single CreateGenesisBlock helper; one global edit each).
    private const string OrigPszTimestamp =
        "\"U.S. News & World Report Jan 28 2016 With His Absence, Trump Dominates Another Debate\"";

    private const string OrigGenesisOutputHex =
        "04c10e83b2703ccf322f7dbd62dd5855ac7c10bd055814ce121ba32607d573b8810c02c0582aed05b4deb9c4b77b26d92428c61256cd42774babea0a073b2ed0c9";

    // The PIVX program names (autotools). Source/.rc filenames are intentionally left unchanged.
    private static readonly (string Region, string PivxName)[] NetworkClasses =
    [
        ("class CMainParams", "main"),
        ("class CTestNetParams", "testnet"),
        ("class CRegTestParams", "regtest"),
    ];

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

        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], spec.GenesisRewardSatoshis,
            origMagic: [0x90, 0xc4, 0xfd, 0xe9], origPort: 51472,
            origGenesisCall: "genesis = CreateGenesisBlock(1454124731, 2402015, 0x1e0ffff0, 1, 250 * COIN);",
            origBech32: "ps", origPosActivationHeight: "259201", patchPos: true);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], spec.GenesisRewardSatoshis,
            origMagic: [0xf5, 0xe6, 0xd5, 0xca], origPort: 51474,
            origGenesisCall: "genesis = CreateGenesisBlock(1454124731, 2402015, 0x1e0ffff0, 1, 250 * COIN);",
            origBech32: "ptestsapling", origPosActivationHeight: null, patchPos: false);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], spec.GenesisRewardSatoshis,
            origMagic: [0xa1, 0xcf, 0x7e, 0xac], origPort: 51476,
            origGenesisCall: "genesis = CreateGenesisBlock(1454124731, 1, 0x207fffff, 1, 250 * COIN);",
            origBech32: "ptestsapling", origPosActivationHeight: null, patchPos: false);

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
        string origBech32, string? origPosActivationHeight, bool patchPos)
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

        // PoS: pull UPGRADE_POS activation to a low height so a fresh mainnet chain stakes quickly.
        // testnet/regtest already activate PoS at height ~201/251, so they are left at PIVX defaults.
        if (patchPos && origPosActivationHeight is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.vUpgrades\[Consensus::UPGRADE_POS\]\.nActivationHeight\s*=\s*{origPosActivationHeight};",
                "consensus.vUpgrades[Consensus::UPGRADE_POS].nActivationHeight           = 201;");
        }

        return c;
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
    /// TODO(box): verify the renamed <c>Makefile.am</c> compiles end-to-end. This rewrites
    /// program/variable identifiers only; if a downstream <c>Makefile.am</c>/test references the old
    /// program name it will need the same rename. The daemon already self-identifies as a coin
    /// (pivxd), so identity + genesis are the primary deliverable and this is secondary.
    /// </remarks>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string daemon = b.BinaryName + "d";          // e.g. mooncoind
        string cli = b.BinaryName + "-cli";          // e.g. mooncoin-cli
        string tx = b.BinaryName + "-tx";            // e.g. mooncoin-tx
        string cliVar = cli.Replace('-', '_');       // mooncoin_cli
        string txVar = tx.Replace('-', '_');         // mooncoin_tx

        string path = Path.Combine(outRoot, MakefileAmRel.Replace('/', Path.DirectorySeparatorChar));
        string m = File.ReadAllText(path);

        // 1. bin_PROGRAMS entries.
        m = PatchSetEngine.ReplaceGlobalOnce(m, "bin_PROGRAMS += pivxd", $"bin_PROGRAMS += {daemon}");
        m = PatchSetEngine.ReplaceGlobalOnce(m, "bin_PROGRAMS += pivx-cli pivx-tx", $"bin_PROGRAMS += {cli} {tx}");

        // 2. Per-program variable prefixes (leave the .cpp/.rc source *values* alone).
        m = RenameProgramVars(m, "pivxd", daemon.Replace('-', '_'));
        m = RenameProgramVars(m, "pivx_cli", cliVar);
        m = RenameProgramVars(m, "pivx_tx", txVar);

        File.WriteAllText(path, m);
    }

    /// <summary>
    /// Renames every <c>&lt;oldPrefix&gt;_VAR</c> assignment/append (SOURCES, CPPFLAGS, CXXFLAGS,
    /// LDFLAGS, LDADD) to <c>&lt;newPrefix&gt;_VAR</c>. Each is a distinct line, so each must match;
    /// missing ones fail loud.
    /// </summary>
    private static string RenameProgramVars(string m, string oldPrefix, string newPrefix)
    {
        // The set of per-program variable suffixes PIVX defines (each appears as a line-leading
        // assignment). SOURCES and LDADD appear twice (a '=' and a '+=' line), so rename all.
        foreach (string suffix in new[] { "_SOURCES", "_CPPFLAGS", "_CXXFLAGS", "_LDFLAGS", "_LDADD" })
        {
            string oldId = oldPrefix + suffix;
            string newId = newPrefix + suffix;
            m = RenameAllLineLeading(m, oldId, newId);
        }

        return m;
    }

    /// <summary>Replaces every line-leading occurrence of <paramref name="oldId"/> (followed by a
    /// space, '=', or '+') with <paramref name="newId"/>. At least one must exist.</summary>
    private static string RenameAllLineLeading(string m, string oldId, string newId)
    {
        string pattern = $@"(?m)^{System.Text.RegularExpressions.Regex.Escape(oldId)}(?=\s*\+?=)";
        var rx = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5));
        if (!rx.IsMatch(m))
        {
            throw new PatchAnchorException($"expected at least one line-leading occurrence of [{oldId}] in Makefile.am");
        }

        return rx.Replace(m, newId);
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
