using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a PACGlobal (PAC, <c>v0.17.x</c>) Masternode clone. PACGlobal is a modern Dash Core 0.17
/// fork (DIP3/LLMQ/BLS) whose block <c>GetHash()</c> is <b>X11</b>, not SHA-256d, so the genesis cannot
/// be mined in managed code. As with <see cref="DashMasternodeGenerator"/>, this generator copies the
/// base tree, rewrites the chain identity in <c>src/chainparams.cpp</c> (timestamp, genesis output
/// pubkey, magic bytes, P2P port, base58 prefixes, genesis reward, masternode-payment start height) per
/// network, and uses <see cref="GenesisH0"/> to turn every <i>active</i> genesis-hash assert into a
/// self-mining loop so the daemon mines its own X11 genesis on first start. The result carries an empty
/// genesis dictionary; the real constants are emitted by the daemon on the build box (read the
/// <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>PACGlobal defines FOUR network classes (<c>CMainParams</c>/<c>CTestNetParams</c>/
/// <c>CDevNetParams</c>/<c>CRegTestParams</c>). The recipe supplies only the three canonical networks
/// (main/testnet/regtest); like Dash, PACGlobal's devnet reuses the testnet identity here. PACGlobal has
/// NO SegWit <c>bech32_hrp</c>, so no HRP is patched.</para>
/// <para>Base-specific quirks captured here:</para>
/// <list type="bullet">
/// <item><description><b>6-arg genesis helper.</b> The pinned base uses the
/// <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward, bool fTestnet)</c> overload  -  the
/// trailing <c>bool</c> picks one of two embedded pszTimestamp/pubkey branches. The replacement keeps
/// all six args (always <c>false</c>) so it compiles and uses the single rebranded false-branch
/// identity. The genesis output pubkey hex + pszTimestamp appear once each (false branch of the shared
/// helper) and are single global edits.</description></item>
/// <item><description><b>base58 is the same syntax on all four networks</b>
/// (<c>std::vector&lt;unsigned char&gt;(1,N)</c>) but with irregular spacing around <c>=</c> (the
/// <c>SECRET_KEY</c> line is alignment-padded), so a whitespace-tolerant regex is used.</description></item>
/// <item><description><b>genesis asserts: main + devnet are active, testnet has none, regtest's is
/// commented out</b> in the base. <see cref="GenesisH0"/>'s regex is not line-anchored, so it rewrites
/// the main + devnet asserts into real mining loops AND also rewrites the <c>// assert(...)</c> inside
/// the regtest comment  -  but that loop stays entirely on the commented line (single statement, no
/// newline), so it is inert: regtest keeps deriving its genesis from <c>genesis.GetHash()</c> on the
/// preceding line. Net effect: two functional mining loops (main + devnet); testnet has no assert and
/// derives its genesis without one (no abort).</description></item>
/// <item><description><b>masternode collateral</b> (1000 PAC) is enforced through DIP3/ProTx (EvoDB),
/// not a single chainparams constant, so it is intentionally NOT patched  -  the base default is fine.</description></item>
/// </list>
/// </remarks>
public sealed class PacGlobalMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"Bitcoin Block #507202: 0000000000000000002dcf88ad7fece8694caf75124ba181e29ce38c76b7c378\"";

    private const string OrigGenesisOutputHex =
        "0411345e927d2d3abb85541e23b211f5b9019f2b240fb9bd4b1c44234993639293846cfc74154d293a3bf7ba74592f5f358127c0062a621d3b153089d0f5bb84e5";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. PACGlobal ships
    // 200 (main) / 50 (testnet) / 4010 (devnet) / 240 (regtest); regtest already low, so left untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.PacGlobal;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.PacGlobal;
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

        long reward = spec.GenesisRewardSatoshis;

        NetworkSpec main = spec.Networks["main"];
        NetworkSpec testnet = spec.Networks["testnet"];
        NetworkSpec regtest = spec.Networks["regtest"];

        // PACGlobal's CreateGenesisBlock(nTime,...) convenience overload takes a trailing `bool fTestnet`
        // that selects which embedded pszTimestamp + genesisOutputScript to use (a "false" and a "true"
        // branch). We rebrand only the false-branch literals (the two global edits above), so EVERY
        // network's replacement call passes `false` to keep one coherent, rebranded genesis identity  -
        // the 6th arg must be present or the patched file won't compile.
        c = PatchNetwork(c, "class CMainParams", main, reward,
            origMagic: [0xc8, 0xe5, 0x61, 0x2c], origPort: 7112,
            origGenesisCall: "genesis = CreateGenesisBlock(1517541873, 340503, 0x1e0ffff0, 1, 50 * COIN, false);",
            origMasternodeStart: "200", origFixedSeeds: "pnSeed6_main");

        // PACGlobal testnet has its own identity (NOT a Dash-default reuse): magic 22 44 66 88, port
        // 29999, a distinct genesis call (nBits 0x1f00ffff, 0 reward, fTestnet=true), and it clears its
        // fixed seeds in the base (vFixedSeeds.clear(); no pnSeed6_test array), so no fixed-seeds anchor
        // is patched. nMasternodePaymentsStartBlock ships 50.
        c = PatchNetwork(c, "class CTestNetParams", testnet, reward,
            origMagic: [0x22, 0x44, 0x66, 0x88], origPort: 29999,
            origGenesisCall: "genesis = CreateGenesisBlock(1573325000, 11404, 0x1f00ffff, 1, 0 * COIN, true);",
            origMasternodeStart: "50", origFixedSeeds: null);

        // PACGlobal's devnet has no recipe entry: reuse the testnet identity values. Devnet/regtest clear
        // their seeds (vFixedSeeds.clear()), so no fixed-seeds anchor is patched there. Devnet's genesis
        // assert IS active (it becomes a mining loop); regtest's is commented out.
        c = PatchNetwork(c, "class CDevNetParams", testnet, reward,
            origMagic: [0xe2, 0xca, 0xff, 0xce], origPort: 19799,
            origGenesisCall: "genesis = CreateGenesisBlock(1417713337, 1096447, 0x207fffff, 1, 50 * COIN, false);",
            origMasternodeStart: "4010", origFixedSeeds: null);

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so its anchor is null and untouched.
        // Devnet and regtest share the same original genesis call literal, but ReplaceInRegion is
        // region-scoped so each is matched exactly once within its own class body.
        c = PatchNetwork(c, "class CRegTestParams", regtest, reward,
            origMagic: [0xfc, 0xc1, 0xb7, 0xdc], origPort: 19899,
            origGenesisCall: "genesis = CreateGenesisBlock(1417713337, 1096447, 0x207fffff, 1, 50 * COIN, false);",
            origMasternodeStart: null, origFixedSeeds: null);

        // Let the daemon mine its own X11 genesis. GetHash() is X11 unconditionally (no time-based algo
        // switch), so no loop preamble is needed. Main + devnet carry ACTIVE hashGenesisBlock asserts that
        // become functional mining loops; testnet has no assert (derives its genesis without one, no
        // abort). Regtest's assert is commented out  -  GenesisH0's regex (not line-anchored) still rewrites
        // the text inside that `// assert(...)`, but the loop stays on the commented line and is inert.
        // PACGlobal uses `#include "chainparams.h"` (quotes) and already includes <arith_uint256.h>, so
        // GenesisH0's angle-bracket auto-add does NOT fire  -  we ensure <cstdio> (for fprintf) ourselves.
        (c, _) = GenesisH0.InjectMiningLoops(c);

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
        string? origMasternodeStart, string? origFixedSeeds)
    {
        // Genesis call: keep the daemon-mined nNonce slot as 0 (the self-mining loop increments it),
        // apply the recipe nTime/nBits/reward. PACGlobal's CreateGenesisBlock(nTime,...) overload is
        // 6-arg with a trailing `bool fTestnet`; we always emit `false` so every network uses the
        // rebranded false-branch pszTimestamp/pubkey. The 6th arg is mandatory for the file to compile.
        // The merkle/hash asserts are rewritten by GenesisH0.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)}, false);");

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

        // base58 prefixes. All four PACGlobal networks write the classic std::vector<unsigned char>(1,N)
        // form, but the spacing around '=' is irregular (SECRET_KEY is alignment-padded: `=     std::`),
        // so a regex that tolerates arbitrary whitespace is used (matching exactly once per region).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // PACGlobal has no SegWit bech32_hrp, so none is patched.

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. PACGlobal uses the SeedSpec6 two-arg array form.
        // Only main/testnet pass a fixed-seeds anchor; devnet/regtest already clear seeds (untouched).
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // Masternode payments start low so a fresh chain pays masternodes quickly. Regtest already ships
        // 240, so its anchor is null and left untouched.
        if (origMasternodeStart is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.nMasternodePaymentsStartBlock\s*=\s*{origMasternodeStart};[^\n]*",
                $"consensus.nMasternodePaymentsStartBlock = {MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture)};");
        }

        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>pacglobald</c>/<c>pacglobal-cli</c>/
    /// <c>pacglobal-tx</c>) to the coin branding via <see cref="MakefileProgramRenamer"/> (both the
    /// <c>bin_PROGRAMS</c> entries and the matching per-program automake variable prefixes  -
    /// <c>pacglobald_</c>, <c>pacglobal_cli_</c>, <c>pacglobal_tx_</c>, where '-' becomes '_'). The
    /// autotools program base name is <c>pacglobal</c>, confirmed in <c>src/Makefile.am</c> at the
    /// pinned base (<c>bin_PROGRAMS += pacglobald</c> and <c>bin_PROGRAMS += pacglobal-cli
    /// pacglobal-tx</c>); the string <c>pacprotocol</c> does NOT appear in that file.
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
        m = MakefileProgramRenamer.Rename(m, "pacglobal", b.BinaryName);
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
        sb.Append("Generated by Forge from PACGlobal ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (X11 `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network with an active assert prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet/devnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine("Masternode collateral is left at the PACGlobal default (1000 COIN), enforced via DIP3/ProTx  -  not a chainparams constant.");
        sb.AppendLine();
        sb.AppendLine("PACGlobal has FOUR networks (main/testnet/devnet/regtest); devnet reuses the testnet identity. PACGlobal has no SegWit bech32 HRP.");
        sb.AppendLine("Active genesis asserts: main + devnet (testnet has none; regtest is commented out in the base), so two genesis-mining loops are injected.");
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
