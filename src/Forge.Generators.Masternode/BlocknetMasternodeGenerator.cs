using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Blocknet (BLOCK) Masternode clone. Blocknet is a legacy PIVX/Dash-family chain
/// (Bitcoin Core ~0.15 era) whose "Service Nodes" are the masternode tier. Its block
/// <c>GetHash()</c> is <b>Quark</b> (<c>HashQuark</c>, unconditional  -  no time/height algo switch),
/// so the genesis cannot be mined in managed C#. As with <see cref="ChaincoinMasternodeGenerator"/>
/// and <see cref="DashMasternodeGenerator"/>, this generator copies the base tree, rewrites the chain
/// identity in <c>src/chainparams.cpp</c> (timestamp, genesis output pubkey, magic bytes, P2P port,
/// base58 prefixes, bech32 HRP, genesis nTime/reward) per network, and uses <see cref="GenesisH0"/>
/// to turn every genesis-hash assert into a self-mining loop so the daemon mines its own Quark
/// genesis on first start. The result carries an empty genesis dictionary; the real constants are
/// emitted by the daemon on the build box (read the <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>Blocknet defines THREE network classes (<c>CMainParams</c>/<c>CTestNetParams</c>/
/// <c>CRegTestParams</c>)  -  no devnet. It carries a SegWit <c>bech32_hrp</c>
/// (<c>block</c>/<c>tblock</c>/<c>blockrt</c>), which is patched when the recipe supplies one.</para>
/// <para><b>Genesis nBits quirk:</b> Blocknet does NOT pass a literal compact-target to
/// <c>CreateGenesisBlock</c>; every network uses
/// <c>UintToArith256(consensus.powLimit).GetCompact()</c> as the nBits argument. The genesis is
/// therefore mined against each network's <c>powLimit</c> (already easy: <c>00000fff...</c> main /
/// <c>3fff...</c> testnet / <c>7fff...</c> regtest), and the recipe's <c>nBits</c> does NOT drive genesis
/// difficulty here. We deliberately preserve the <c>UintToArith256(consensus.powLimit).GetCompact()</c>
/// expression (only nTime/nonce/reward are rewritten) so the mined genesis still clears the chain's
/// PoW limit. Because the genesis call is a single physical line with that nested expression, the
/// genesis edit is a regex that keeps the middle argument verbatim.</para>
/// <para><b>Service-node start height:</b> Blocknet's Service Nodes are NOT gated by a
/// <c>nMasternodePaymentsStartBlock</c>-style consensus constant in <c>chainparams.cpp</c> (no such
/// field exists), so there is NO masternode-start anchor to pull  -  service-node activation/payout
/// timing is handled elsewhere (servicenode subsystem), which is box-remaining, not a chainparams
/// edit.</para>
/// <para>Quark <c>GetHash()</c> is unconditional, so the injected loop needs no preamble  -  grinding
/// <c>nNonce</c> changes <c>GetHash()</c> directly. All asserts (hashGenesisBlock and hashMerkleRoot,
/// every network) use the <c>uint256S("0x...")</c> form, so <see cref="GenesisH0"/> rewrites them
/// cleanly. The file includes both <c>&lt;chainparams.h&gt;</c> and <c>&lt;arith_uint256.h&gt;</c>, so
/// GenesisH0's <c>&lt;cstdio&gt;</c> guard fires on the former.</para>
/// </remarks>
public sealed class BlocknetMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"decentralized consensus based democracy is the future\"";

    private const string OrigGenesisOutputHex =
        "0452c91a00518fb8c6d38100341f88499554284d1ba75097cc25ae5a0d811835c63d2cb46c8855304bca81c452b63ce71fcb6897d06f8000450841f72602457f74";

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Blocknet;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Blocknet
            && string.Equals(spec.Algorithm, "quark", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; Quark genesis self-mining injected (mined against powLimit)"));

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

        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0xa1, 0xa0, 0xa2, 0xa3], origPort: 41412,
            origGenesisNTime: 1502214073,
            origPubkeyPrefix: "std::vector<unsigned char>(1,26)",
            origScriptPrefix: "std::vector<unsigned char>(1,28)",
            origSecretPrefix: "std::vector<unsigned char>(1,154)",
            origBech32: "block", origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0x45, 0x76, 0x65, 0xbb], origPort: 41474,
            origGenesisNTime: 1548018283,
            origPubkeyPrefix: "std::vector<unsigned char>(1,139)",
            origScriptPrefix: "std::vector<unsigned char>(1,19)",
            origSecretPrefix: "std::vector<unsigned char>(1,239)",
            origBech32: "tblock", origFixedSeeds: "pnSeed6_test");

        // Regtest already clears its fixed seeds (vFixedSeeds.clear()), so no fixed-seeds anchor.
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xa1, 0xcf, 0x7e, 0xac], origPort: 41489,
            origGenesisNTime: 1454124731,
            origPubkeyPrefix: "std::vector<unsigned char>(1,139)",
            origScriptPrefix: "std::vector<unsigned char>(1,19)",
            origSecretPrefix: "std::vector<unsigned char>(1,239)",
            origBech32: "blockrt", origFixedSeeds: null);

        // Let the daemon mine its own Quark genesis for every network. GetHash() is HashQuark
        // unconditionally (no time/height switch), so no loop preamble is needed: grinding nNonce
        // changes GetHash() directly. Every hashGenesisBlock/hashMerkleRoot assert uses the
        // uint256S("0x...") form, so GenesisH0 rewrites them all. The file includes <chainparams.h>
        // and <arith_uint256.h>, so GenesisH0 auto-adds <cstdio> for the loop's fprintf.
        (c, _) = GenesisH0.InjectMiningLoops(c);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, uint origGenesisNTime,
        string origPubkeyPrefix, string origScriptPrefix, string origSecretPrefix,
        string origBech32, string? origFixedSeeds)
    {
        // Genesis call (single physical line):
        //   genesis = CreateGenesisBlock(<nTime>, <nNonce>, UintToArith256(consensus.powLimit).GetCompact(), 1, <reward>);
        // The nBits argument is the powLimit-derived compact target, NOT a literal. We PRESERVE that
        // expression verbatim (the genesis is mined against the network's already-easy powLimit) and
        // rewrite only nTime -> recipe, nNonce -> 0 (the self-mining loop increments it), and
        // reward -> recipe. The original nonce differs per network (main 734967, testnet/regtest 2)
        // and the original reward literal differs (250 vs 50 * COIN), so a regex pinned on the
        // network-unique original nTime tolerates both while keeping the powLimit expression and
        // nVersion intact. The merkle/hash asserts are rewritten by GenesisH0.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            $@"genesis = CreateGenesisBlock\({origGenesisNTime.ToString(CultureInfo.InvariantCulture)},\s*\d+,\s*UintToArith256\(consensus\.powLimit\)\.GetCompact\(\),\s*1,\s*[^;]*\);",
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, UintToArith256(consensus.powLimit).GetCompact(), 1, {reward.ToString(CultureInfo.InvariantCulture)});");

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

        // base58 prefixes. Blocknet writes the exact RHS literals below per network (SECRET_KEY is
        // alignment-padded with spaces before its value), so match the exact original RHS per network.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = {origPubkeyPrefix};",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = {origScriptPrefix};",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] =     {origSecretPrefix};",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // bech32 HRP (Blocknet carries one per network; patched only when the recipe supplies one).
        if (!string.IsNullOrEmpty(net.Bech32Hrp))
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"bech32_hrp = \"{origBech32}\";",
                $"bech32_hrp = \"{net.Bech32Hrp}\";");
        }

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. Blocknet uses the SeedSpec6 two-arg array form
        // (pnSeed6_main + ARRAYLEN(pnSeed6_main)). Regtest ships vFixedSeeds.clear(), so its anchor is
        // null and left untouched.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // NOTE: Blocknet's Service Nodes (its masternode tier) are NOT gated by an
        // nMasternodePaymentsStartBlock-style consensus constant in chainparams.cpp, so there is no
        // masternode-start anchor to pull here (service-node timing is box-remaining).

        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>blocknetd</c>/<c>blocknet-cli</c>/<c>blocknet-tx</c>)
    /// to the coin branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c>
    /// entries and the matching per-program automake variable prefixes). The base prefix is
    /// <c>blocknet</c> (confirmed from <c>src/Makefile.am</c>: <c>blocknetd</c> /
    /// <c>blocknet_cli_*</c> / <c>blocknet_tx_*</c>).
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
        m = MakefileProgramRenamer.Rename(m, "blocknet", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "quark",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "Blocknet's GetHash() is Quark (HashQuark). The genesis nBits is derived from the "
                + "network powLimit (UintToArith256(consensus.powLimit).GetCompact()), so the daemon "
                + "grinds nNonce against powLimit. Read the GENESISMINE line from stderr and pin the "
                + "printed hash.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = "UintToArith256(powLimit).GetCompact() (preserved)",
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
        sb.Append("Generated by Forge from Blocknet ").Append(spec.BaseVersion)
            .Append("  -  Masternode (Service Node) chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (Quark `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Genesis nBits is the powLimit-derived compact target");
        sb.AppendLine("(`UintToArith256(consensus.powLimit).GetCompact()`), preserved per network  -  the daemon grinds");
        sb.AppendLine("the nonce against each network's already-easy powLimit, so the recipe `nBits` does not drive");
        sb.AppendLine("genesis difficulty for this base.");
        sb.AppendLine();
        sb.AppendLine("Service Nodes (Blocknet's masternode tier) are NOT gated by a chainparams start-block constant,");
        sb.AppendLine("so no masternode-start height is patched here (service-node timing is box-remaining).");
        sb.AppendLine();
        sb.AppendLine("Blocknet has THREE networks (main/testnet/regtest) and a SegWit bech32 HRP (block/tblock/blockrt).");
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
