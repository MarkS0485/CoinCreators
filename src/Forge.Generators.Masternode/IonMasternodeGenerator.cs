using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates an ION (Ionomy) Masternode clone. ION is a <b>Dash 0.14 rebase</b> (DIP3/LLMQ + BLS) that
/// also carries <c>libzerocoin</c> and is a <b>hybrid PoW/PoS</b> chain. Like
/// <see cref="DashMasternodeGenerator"/> it copies the base tree, rewrites the chain-identity values in
/// <c>src/chainparams.cpp</c> (timestamp, genesis output pubkey, magic bytes, P2P port, base58 prefixes,
/// bech32 HRP, genesis reward, masternode-payment start height) per network, and uses
/// <see cref="GenesisH0"/> to turn every genesis-hash assert into a self-mining loop so the daemon mines
/// its own genesis on first start. The result carries an empty genesis dictionary; the real constants are
/// emitted by the daemon on the build box (read the <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para><b>FOUR networks.</b> ION defines <c>CMainParams</c>/<c>CTestNetParams</c>/<c>CDevNetParams</c>/
/// <c>CRegTestParams</c>. As with Dash the recipe supplies only main/testnet/regtest; the devnet reuses
/// the testnet identity. ION DOES carry a SegWit-style <c>bech32_hrp</c> per network
/// (<c>ion</c>/<c>tion</c>/<c>iondn</c>/<c>ionrt</c>), patched when the recipe supplies one.</para>
///
/// <para><b>6-arg genesis helper.</b> ION's convenience overload is
/// <c>CreateGenesisBlock(nTxTime, nTime, nNonce, nBits, nVersion, reward)</c>  -  the coinbase tx carries
/// its own <c>nTime</c> (<c>txNew.nTime = nTxTime</c>) like Peercoin, so there are TWO time slots. We
/// apply the recipe's single nTime to BOTH, zero the nonce (the mining loop increments it), set the recipe
/// nBits/reward, and preserve <c>nVersion</c> (genesis is built with <c>nVersion = 1</c>).</para>
///
/// <para><b>Genesis hash is SHA-256d, not X11 (the big quirk).</b> ION's <c>CBlockHeader::GetHash()</c> is
/// <i>version-dispatched</i>: <c>HashX11(...)</c> only when <c>(nVersion &amp; BLOCKTYPEBITS_MASK) ==
/// BLOCKTYPE_MINING</c>, else plain SHA-256d <c>Hash(...)</c>. <c>BLOCKTYPE_MINING == (0x01 &lt;&lt; 26) ==
/// 0x04000000</c> and <c>BLOCKTYPEBITS_MASK == 0x1C000000</c>; the genesis <c>nVersion</c> is <c>1</c>, so
/// <c>1 &amp; 0x1C000000 == 0 == BLOCKTYPE_STAKING</c>  -  the genesis is hashed with <b>SHA-256d</b>. This is
/// harmless to GenesisH0 because the injected loop grinds the nonce against the daemon's own
/// <c>genesis.GetHash()</c> (whatever algorithm that dispatches to), so it mines a valid genesis
/// regardless. The <c>algorithm</c> label written to <c>genesis-mining.json</c> is requested as
/// <c>"x11"</c> (ION's live PoW algorithm) but the genesis itself is mined as SHA-256d  -  documented here so
/// the box operator is not surprised by the printed hash.</para>
///
/// <para><b>Per-network genesis-assert shapes.</b> main has BOTH a hashGenesisBlock assert and a merkle
/// assert (both with the <c>0x</c> prefix GenesisH0 expects). testnet has ONLY a hashGenesisBlock assert.
/// regtest builds its genesis with an in-constructor nonce loop and then asserts a pinned hash WITHOUT the
/// <c>0x</c> prefix  -  that assert is normalised to the <c>0x</c> form first so GenesisH0 converts it (the
/// pre-existing loop is harmless: the daemon-mined genesis already meets the target, so GenesisH0's loop
/// runs zero extra iterations but still prints GENESISMINE and re-pins the hash). devnet has NO
/// hashGenesisBlock assert (it derives a devnet genesis via <c>FindDevNetGenesisBlock</c>), so no loop is
/// injected there  -  only its identity literals are patched. Net: three mining loops injected
/// (main/testnet/regtest).</para>
///
/// <para><b>Include form.</b> ION uses <c>#include "chainparams.h"</c> (quotes, not angle brackets), so
/// GenesisH0's auto-add of <c>&lt;cstdio&gt;</c>/<c>&lt;arith_uint256.h&gt;</c> (which keys on the
/// angle-bracket form) does not fire. <c>arith_uint256.h</c> is already included by ION; we inject
/// <c>&lt;cstdio&gt;</c> ourselves (for the loop's <c>fprintf</c>) after the quoted <c>chainparams.h</c>
/// include.</para>
///
/// <para><b>PoS / genesis-reward-cap handling decision.</b> ION's genesis (height 0) is a PoW block hashed
/// with SHA-256d and its consensus PoS/zerocoin activations all start well above height 0 (main
/// POSStartHeight=1001, regtest POSStartHeight=250, ZerocoinStartHeight=350), so reaching the mined
/// genesis needs no staking  -  unlike Peercoin there is no height-0 stake-modifier checkpoint to drop. The
/// genesis reward is left threaded from the recipe (mirroring Dash, which threads its reward without a
/// genesis-coinbase cap abort). ION ships a tiny <c>1 * COIN</c> genesis reward on every network; if the
/// box ever reports a "bad-cb-amount"/genesis-reward abort, dropping the genesis reward to 0 (Peercoin
/// style) is the remediation  -  flagged as a box-remaining risk, NOT pre-emptively applied.</para>
///
/// <para>Masternode collateral is enforced via DIP3/ProTx (EvoDB), not a single chainparams constant, so
/// it is intentionally NOT patched. The masternode-reward split lives in ION's reward code (not
/// chainparams) and is left at the base default for this demo.</para>
/// </remarks>
public sealed class IonMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared 6-arg genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"The Guardian: [2nd Feb 2017] Finsbury Park mosque wins apology and damages from Thomson Reuters\"";

    private const string OrigGenesisOutputHex =
        "045622582bdfad9366cdff9652d35a562af17ea4e3462d32cd988b32919ba2ff4bc806485be5228185ad3f75445039b6e744819c4a63304277ca8d20c99a6acec8";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. ION ships
    // 100000 (main) / 4010 (testnet+devnet) / 240 (regtest); regtest already low, so left untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Ion;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Ion;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + masternode params patched; genesis self-mining injected (SHA-256d genesis; live PoW is X11)"));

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

        c = PatchNetwork(c, "class CMainParams", main, reward,
            origMagic: [0xc4, 0xe1, 0xd8, 0xec], origPort: 12700,
            origGenesisCall: "genesis = CreateGenesisBlock(1486045800, 1486045800, 28884498, 0x1e00ffff, 1, 1 * COIN);",
            origBech32: "ion", origMasternodeStart: "100000", origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", testnet, reward,
            origMagic: [0xdb, 0x86, 0xfc, 0x69], origPort: 27170,
            origGenesisCall: "genesis = CreateGenesisBlock(1486045800, 1491737471, 2263997, 0x1e0ffff0, 1, 1 * COIN);",
            origBech32: "tion", origMasternodeStart: "4010", origFixedSeeds: "pnSeed6_test");

        // ION's devnet has no recipe entry: reuse the testnet identity values. Devnet clears its seeds and
        // has NO hashGenesisBlock assert (it derives a devnet genesis via FindDevNetGenesisBlock), so no
        // fixed-seeds anchor is patched and no mining loop is injected here  -  only its identity literals.
        c = PatchNetwork(c, "class CDevNetParams", testnet, reward,
            origMagic: [0xe2, 0xca, 0xff, 0xce], origPort: 19799,
            origGenesisCall: "genesis = CreateGenesisBlock(1486045800, 1491737471, 1096447, 0x207fffff, 1, 1 * COIN);",
            origBech32: "iondn", origMasternodeStart: "4010", origFixedSeeds: null);

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so its anchor is null. Regtest clears
        // its seeds, so no fixed-seeds anchor. Its genesis is built with an in-constructor nonce loop.
        c = PatchNetwork(c, "class CRegTestParams", regtest, reward,
            origMagic: [0xb5, 0x9a, 0x39, 0x9e], origPort: 19994,
            origGenesisCall: "genesis = CreateGenesisBlock(1575851148, 1575851149, 2263997, 0x207fffff, 1, 1 * COIN);",
            origBech32: "ionrt", origMasternodeStart: null, origFixedSeeds: null);

        // Normalise the regtest hashGenesisBlock assert: ION writes it WITHOUT the 0x prefix (unlike
        // main/testnet), so GenesisH0's `uint256S("0x...")` regex would miss it. Add the 0x so the assert
        // is converted to a mining loop  -  the pinned hash will not match our changed coinbase otherwise and
        // the daemon would abort at its own genesis.
        c = PatchSetEngine.ReplaceInRegion(c, "class CRegTestParams",
            "assert(consensus.hashGenesisBlock == uint256S(\"096c2a836db3e72323c8486865a266f422778852a38f62e3af9691b95ae28eab\"));",
            "assert(consensus.hashGenesisBlock == uint256S(\"0x096c2a836db3e72323c8486865a266f422778852a38f62e3af9691b95ae28eab\"));");

        // Ensure <cstdio> for the loop's fprintf. ION uses `#include "chainparams.h"` (quotes), so
        // GenesisH0's angle-bracket auto-add does not fire; arith_uint256.h is already included by ION.
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "#include \"chainparams.h\"",
                "#include \"chainparams.h\"\n#include <cstdio>");
        }

        // Let the daemon mine its own genesis for every network that has a hashGenesisBlock assert
        // (main/testnet/regtest -> three loops; devnet has none). Each assert becomes the self-mining loop;
        // each merkle assert (main only) is dropped. GetHash() is version-dispatched (SHA-256d for the
        // nVersion=1 genesis), so the loop needs no algorithm-specific preamble.
        (c, _) = GenesisH0.InjectMiningLoops(c);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall,
        string origBech32, string? origMasternodeStart, string? origFixedSeeds)
    {
        // Genesis call (6-arg: nTxTime, nTime, nNonce, nBits, nVersion, reward). Apply the recipe nTime to
        // BOTH time slots, zero the nonce (the mining loop increments it), set recipe nBits/reward, keep
        // nVersion = 1. The merkle/hash asserts are rewritten by GenesisH0.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, {net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");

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

        // base58 prefixes. ION writes `std::vector<unsigned char>(1,N)` (no space after the comma);
        // SECRET_KEY is alignment-padded before the '=', so the regex tolerates the spacing and replaces
        // only the value literal (leaving the inline // comments intact).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // bech32 HRP (ION carries one per network; patched only when the recipe supplies one).
        if (!string.IsNullOrEmpty(net.Bech32Hrp))
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"bech32_hrp = \"{origBech32}\";",
                $"bech32_hrp = \"{net.Bech32Hrp}\";");
        }

        // Seed nodes: when configured, drop the base's compiled fixed seeds AND its DNS seeds, then add the
        // configured ones. ION uses the SeedSpec6 two-arg array form. Only main/testnet pass a fixed-seeds
        // anchor; devnet/regtest already clear seeds and are left untouched.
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
    /// Renames the autotools program names (<c>iond</c>/<c>ion-cli</c>/<c>ion-tx</c>) to the coin branding
    /// via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c> entries and the matching
    /// per-program automake variable prefixes, where '-' becomes '_'). ION's other programs are left
    /// untouched: their variable prefixes differ from the daemon/cli/tx triple.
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
        m = MakefileProgramRenamer.Rename(m, "ion", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "x11",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "NOTE: ION's GetHash() is version-dispatched; the nVersion=1 genesis is hashed with "
                + "SHA-256d, not X11 (X11 is ION's live PoW algorithm). The loop grinds against the "
                + "daemon's own GetHash(), so it mines a valid genesis regardless. Read the GENESISMINE "
                + "line from stderr and pin the printed hash.",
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
        sb.Append("Generated by Forge from ION ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain (Dash 0.14 rebase: DIP3/LLMQ + libzerocoin, hybrid PoW/PoS), live PoW algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box**. ION's `GetHash()` is version-dispatched:");
        sb.AppendLine("the `nVersion = 1` genesis is hashed with **SHA-256d** (X11 only applies to BLOCKTYPE_MINING");
        sb.AppendLine("blocks, `nVersion & 0x1C000000 == 0x04000000`). The GenesisH0 loop grinds against the daemon's");
        sb.AppendLine("own `GetHash()`, so it mines a valid genesis regardless of algorithm.");
        sb.AppendLine("On first start each network with a genesis assert (main/testnet/regtest) prints a");
        sb.AppendLine("`GENESISMINE` line on stderr  -  pin those hashes. (devnet derives its genesis separately.)");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet/devnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine("Masternode collateral is left at the ION default, enforced via DIP3/ProTx  -  not a chainparams constant.");
        sb.AppendLine();
        sb.AppendLine("ION has FOUR networks (main/testnet/devnet/regtest); devnet reuses the testnet identity.");
        sb.AppendLine("ION carries a bech32 HRP per network (ion/tion/iondn/ionrt).");
        sb.AppendLine();
        sb.AppendLine("Box-remaining risk: ION's genesis reward is left threaded from the recipe (mirroring Dash).");
        sb.AppendLine("If the daemon aborts at its own genesis with a coinbase-reward error, drop the genesis reward to 0.");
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
            sb.Append("- bech32 hrp: ").AppendLine(string.IsNullOrEmpty(net.Bech32Hrp) ? "(base default)" : net.Bech32Hrp);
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
