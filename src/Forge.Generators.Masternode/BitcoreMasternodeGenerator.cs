using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Bitcore (BTX) Masternode clone  -  the LIMXTEC chain
/// (<c>github.com/LIMXTEC/BitCore</c>), NOT the BitPay "bitcore" JavaScript library. Bitcore is a
/// Bitcoin-Core-0.15-base, Dash-0.12-lineage masternode chain (legacy masternode list, NO DIP3/BLS)
/// whose live PoW is the <c>timetravel10</c> family (<c>HashTimeTravel</c>/<c>Mega_Btx</c>, exposed
/// via <c>GetPoWHash()</c>). As with <see cref="TerracoinMasternodeGenerator"/> and
/// <see cref="ChaincoinMasternodeGenerator"/>, this generator copies the base tree, rewrites the chain
/// identity in <c>src/chainparams.cpp</c> (timestamp, genesis output pubkey, magic bytes, P2P port,
/// base58 prefixes, bech32 HRP, genesis reward, masternode-payment start height) per network, and uses
/// <see cref="GenesisH0"/> to turn every genesis-hash assert into a self-mining loop so the daemon
/// mines its own genesis on first start. The result carries an empty genesis dictionary; the real
/// constants are emitted by the daemon on the build box (read the <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>Bitcore defines THREE network classes (<c>CMainParams</c>/<c>CTestNetParams</c>/
/// <c>CRegTestParams</c>)  -  no devnet, so this models on the Chaincoin/Terracoin (3-network)
/// generators rather than Dash (4-network).</para>
/// <para><b>Genesis hash is SHA-256d, not timetravel10.</b> Bitcore's
/// <c>CBlockHeader::GetHash()</c> is the standard <c>SerializeHash(*this)</c> (double-SHA256); the
/// timetravel10/Mega_Btx algorithm lives in the separate <c>GetPoWHash()</c> and is time-gated by
/// fork heights. The genesis assert checks <c>consensus.hashGenesisBlock == genesis.GetHash()</c>
/// (the SHA-256d serialization hash), so the <see cref="GenesisH0"/> loop  -  which grinds
/// <c>nNonce</c> until <c>UintToArith256(genesis.GetHash())</c> meets the target  -  mines the correct
/// SHA-256d genesis with no preamble (the same way the stock genesis was found, nNonce=9377). The
/// <c>timetravel10</c> algorithm id is recorded in the genesis-mining manifest for the catalogue only.</para>
/// <para>Quirks vs Terracoin: (1) Bitcore DOES carry a SegWit <c>bech32_hrp</c> per network
/// (<c>btx</c>/<c>testnet1btx</c>/<c>regtest1btx</c>, Core-0.15 SegWit), which is patched when the
/// recipe supplies one (like Chaincoin). (2) The include is <c>#include &lt;chainparams.h&gt;</c>
/// (angle-bracket form), which <see cref="GenesisH0"/>'s include-guard matches, so <c>&lt;cstdio&gt;</c>
/// and <c>&lt;arith_uint256.h&gt;</c> are auto-added for the injected loop. (3) base58 prefixes are
/// plain <c>std::vector&lt;unsigned char&gt;(1,N)</c> literals  -  no arithmetic forms. (4) Every
/// genesis/merkle assert already carries the <c>0x</c> prefix, so no normalisation is needed before
/// <see cref="GenesisH0"/> runs. (5) CMainParams and CRegTestParams ship the IDENTICAL genesis call
/// (<c>1492973331, 9377, 0x1e0ffff0, 1, 0 * COIN</c>); region-scoped patching keeps them independent.</para>
/// </remarks>
public sealed class BitcoreMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"Powerde by Bitsend-Europecoin-Diamond-MAC-B3 23/Apr/2017\"";

    private const string OrigGenesisOutputHex =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. Bitcore ships
    // 50 (main) / 10 (testnet) / 240 (regtest); regtest already low, so it is left untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Bitcore;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Bitcore;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + masternode params patched; sha256d genesis self-mining injected"));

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
            origMagic: [0xf9, 0xbe, 0xb4, 0xd9], origPort: 8555,
            origGenesisCall: "genesis = CreateGenesisBlock(1492973331, 9377, 0x1e0ffff0, 1, 0 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,3)",
            origScriptPrefix: "std::vector<unsigned char>(1,125)",
            origSecretPrefix: "std::vector<unsigned char>(1,128)",
            origBech32: "btx", origMasternodeStart: "50", origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xfd, 0xd2, 0xc8, 0xf1], origPort: 8666,
            origGenesisCall: "genesis = CreateGenesisBlock(1493124695, 1728920, 0x1e0ffff0, 1, 12.5 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,111)",
            origScriptPrefix: "std::vector<unsigned char>(1,196)",
            origSecretPrefix: "std::vector<unsigned char>(1,239)",
            origBech32: "testnet1btx", origMasternodeStart: "10", origFixedSeeds: "pnSeed6_test");

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so its anchor is null. Its seeds are
        // explicitly cleared in the regtest constructor, so there is no fixed-seeds anchor to patch.
        // NOTE: regtest's genesis call is byte-identical to CMainParams'  -  region-scoped patching keeps
        // them independent.
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 19444,
            origGenesisCall: "genesis = CreateGenesisBlock(1492973331, 9377, 0x1e0ffff0, 1, 0 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,111)",
            origScriptPrefix: "std::vector<unsigned char>(1,196)",
            origSecretPrefix: "std::vector<unsigned char>(1,239)",
            origBech32: "regtest1btx", origMasternodeStart: null, origFixedSeeds: null);

        // Let the daemon mine its own SHA-256d genesis for every network. GetHash() is SHA-256d
        // (SerializeHash), so no loop preamble is needed  -  grinding nNonce changes GetHash() directly.
        // Every genesis/merkle assert already carries 0x, so no normalisation is required first;
        // GenesisH0's regexes match them directly. Bitcore uses `#include <chainparams.h>` (angle
        // brackets), so GenesisH0 auto-adds <cstdio> (fprintf) and <arith_uint256.h> (the loop's
        // arith_uint256/UintToArith256) for the injected loop.
        (c, _) = GenesisH0.InjectMiningLoops(c);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall,
        string origPubkeyPrefix, string origScriptPrefix, string origSecretPrefix,
        string origBech32, string? origMasternodeStart, string? origFixedSeeds)
    {
        // Genesis call: keep the daemon-mined nNonce slot as 0 (the self-mining loop increments it),
        // apply the recipe nTime/nBits/reward. The merkle/hash asserts are rewritten by GenesisH0.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");

        // Magic bytes (substring match leaves any trailing comment intact).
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

        // base58 prefixes. Bitcore writes plain `std::vector<unsigned char>(1,N)` literals (no
        // arithmetic forms), so match the exact original RHS literal per network.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = {origPubkeyPrefix};",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = {origScriptPrefix};",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] =     {origSecretPrefix};",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // bech32 HRP (Bitcore carries one per network; patched only when the recipe supplies one).
        if (!string.IsNullOrEmpty(net.Bech32Hrp))
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"bech32_hrp = \"{origBech32}\";",
                $"bech32_hrp = \"{net.Bech32Hrp}\";");
        }

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. Bitcore uses the SeedSpec6 two-arg array form.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // Masternode payments start low so a fresh chain pays masternodes quickly. Regtest already
        // ships 240, so its anchor is null and left untouched. The line may carry a trailing comment
        // (testnet does), so the regex consumes the rest of the line.
        if (origMasternodeStart is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.nMasternodePaymentsStartBlock\s*=\s*{origMasternodeStart};[^\n]*",
                $"consensus.nMasternodePaymentsStartBlock = {MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture)};");
        }

        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>bitcored</c>/<c>bitcore-cli</c>/<c>bitcore-tx</c>) to
    /// the coin branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c> entries
    /// and the matching per-program automake variable prefixes  -  <c>bitcored_*</c>, <c>bitcore_cli_*</c>,
    /// <c>bitcore_tx_*</c>). The underlying source files (<c>bitcoind.cpp</c>/<c>bitcoin-cli.cpp</c>/
    /// <c>bitcoin-tx.cpp</c>) keep their names; autotools still builds the renamed programs from them.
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
        m = MakefileProgramRenamer.Rename(m, "bitcore", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "timetravel10",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "Bitcore's genesis GetHash() is SHA-256d (SerializeHash); timetravel10 is the live PoW "
                + "(GetPoWHash, time-gated). Read the GENESISMINE line from stderr and pin the printed hash.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "timetravel10",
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
        sb.Append("Generated by Forge from Bitcore ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain, live PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** via the GenesisH0 loop. Bitcore's genesis");
        sb.AppendLine("`GetHash()` is SHA-256d (`SerializeHash`); `timetravel10` (HashTimeTravel/Mega_Btx) is the");
        sb.AppendLine("live PoW exposed via `GetPoWHash()` and is time-gated by fork heights  -  not a genesis concern.");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine("Bitcore uses the legacy Dash-0.12 masternode list (no DIP3/BLS); masternode collateral is left at the base default.");
        sb.AppendLine();
        sb.AppendLine("Bitcore has THREE networks (main/testnet/regtest), no devnet, and a SegWit bech32 HRP (btx/testnet1btx/regtest1btx).");
        sb.AppendLine("This is the LIMXTEC BitCore chain, NOT the BitPay 'bitcore' JavaScript library.");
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
