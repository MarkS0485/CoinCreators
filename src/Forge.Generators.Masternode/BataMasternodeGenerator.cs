using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Bata (BTA) Masternode clone. Bata is a legacy Dash 0.12.x masternode list grafted onto
/// Bitcoin Core 0.17 (via the FXTC fork), so it carries SegWit + a bech32 HRP, the
/// <c>std::vector&lt;unsigned char&gt;(1,NN)</c> base58 form, and the canonical <c>uint256S("0x...")</c>
/// genesis asserts. Like <see cref="ChaincoinMasternodeGenerator"/> and
/// <see cref="DashMasternodeGenerator"/>, this generator copies the base tree, rewrites the chain
/// identity in <c>src/chainparams.cpp</c> (timestamp, genesis output pubkey, magic bytes, P2P port,
/// base58 prefixes, bech32 HRP, genesis reward, masternode-payment start height) per network, and uses
/// <see cref="GenesisH0"/> to turn every live genesis-hash assert into a self-mining loop so the daemon
/// mines its own genesis on first start. The result carries an empty genesis dictionary; the real
/// constants are emitted by the daemon on the build box (read the <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>Bata defines THREE network classes (<c>CMainParams</c>/<c>CTestNetParams</c>/
/// <c>CRegTestParams</c>)  -  no devnet. It DOES carry a SegWit <c>bech32_hrp</c>
/// (<c>bata</c>/<c>testnet1bata</c>/<c>regtest1bata</c>), patched when the recipe supplies one.</para>
/// <para><b>Multi-algo genesis.</b> Bata's live PoW is multi-algo: <c>CBlockHeader::GetPoWHash()</c>
/// (<c>src/primitives/block.cpp</c>) dispatches on <c>nVersion</c>  -  if the version-top bits are not set
/// it uses scrypt, otherwise it switches on <c>nVersion &amp; ALGO_VERSION_MASK</c>
/// (sha256d/scrypt/nist5/lyra2z/x11/x16r). The genesis blocks use <c>nVersion = 1</c>, so
/// <c>GetPoWHash()</c> would route to scrypt  -  but that is irrelevant to the genesis here. The chain's
/// <i>identity</i> hash (<c>consensus.hashGenesisBlock</c>) is the plain sha256d header hash
/// (<c>CBlockHeader::GetHash()</c>, an unconditional <c>SerializeHash</c>), and every chainparams assert
/// is <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> against that <c>GetHash()</c>.
/// Bitcoin Core 0.17 does not run <c>CheckProofOfWork(GetPoWHash())</c> against the hardcoded genesis at
/// startup; it only matches <c>hashGenesisBlock</c>. <see cref="GenesisH0"/>'s loop grinds
/// <c>genesis.GetHash()</c> (sha256d) against <c>nBits</c> and pins <c>hashGenesisBlock = GetHash()</c>  -
/// exactly the value the assert expects  -  so modelling the genesis as sha256d is correct and needs no
/// loop preamble (unlike Ravencoin's nKAWPOWActivationTime push). <c>WriteGenesisMiningJson</c> therefore
/// records <c>sha256d</c>.</para>
/// <para><b>Quirks.</b> (1) Only <c>CMainParams</c> ships a LIVE genesis assert; testnet's and regtest's
/// hash/merkle asserts are already commented out (<c>//assert(...)</c>), so <see cref="GenesisH0"/>
/// injects exactly ONE mining loop (main) and the commented asserts are left untouched  -  testnet/regtest
/// already self-compute <c>hashGenesisBlock = genesis.GetHash()</c> with no assert, which is what we want.
/// (2) Regtest's genesis call uses <c>consensus.nMinimumSubsidy</c> as the reward literal (not
/// <c>N * COIN</c>), so its <c>origGenesisCall</c> anchor matches that exact RHS. (3) Bata writes
/// <c>base58Prefixes[SECRET_KEY] =     ...</c> with five-space alignment padding (like Chaincoin), so the
/// SECRET_KEY anchor includes that padding. (4) Bata uses <c>#include &lt;chainparams.h&gt;</c> (angle
/// brackets) so <see cref="GenesisH0"/> auto-adds <c>&lt;cstdio&gt;</c> + <c>&lt;arith_uint256.h&gt;</c>
/// for the loop.</para>
/// </remarks>
public sealed class BataMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp = "\"BATA\"";

    // Genesis output pubkey hex (FXTC/Dash lineage; passed bare to ParseHex(...), unique in the file).
    private const string OrigGenesisOutputHex =
        "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. Bata ships
    // 50 (main) / 10 (testnet) / 240 (regtest); regtest already low, so its anchor is left untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Bata;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Bata;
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
            origMagic: [0x34, 0xc3, 0xaf, 0xeb], origPort: 5784,
            origGenesisCall: "genesis = CreateGenesisBlock(1410001075, 20946, 0x1e0ffff0, 1, 88 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,25)",
            origScriptPrefix: "std::vector<unsigned char>(1,85)",
            origSecretPrefix: "std::vector<unsigned char>(1,188)",
            origBech32: "bata", origMasternodeStart: "50", origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xba, 0xad, 0xaf, 0xc5], origPort: 33813,
            origGenesisCall: "genesis = CreateGenesisBlock(1503885814, 698199, 0x1e0ffff0, 1, 88 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,111)",
            origScriptPrefix: "std::vector<unsigned char>(1,196)",
            origSecretPrefix: "std::vector<unsigned char>(1,239)",
            origBech32: "testnet1bata", origMasternodeStart: "10", origFixedSeeds: "pnSeed6_test");

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so its anchor is null. Its genesis
        // call uses consensus.nMinimumSubsidy (not N * COIN) as the reward literal; the genesis/merkle
        // asserts here are already commented out, so GenesisH0 leaves them alone. Regtest clears its
        // fixed seeds, so no fixed-seeds anchor is patched.
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 33814,
            origGenesisCall: "genesis = CreateGenesisBlock(1296688602, 0, 0x207fffff, 1, consensus.nMinimumSubsidy);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,88)",
            origScriptPrefix: "std::vector<unsigned char>(1,28)",
            origSecretPrefix: "std::vector<unsigned char>(1,221)",
            origBech32: "regtest1bata", origMasternodeStart: null, origFixedSeeds: null);

        // Let the daemon mine its own sha256d genesis. The consensus identity hash is GetHash() (an
        // unconditional sha256d SerializeHash); the live `assert(consensus.hashGenesisBlock ==
        // uint256S("0x..."))` (CMainParams only  -  testnet/regtest asserts are already commented out)
        // becomes a self-mining loop that grinds nNonce until GetHash() meets nBits, then pins
        // hashGenesisBlock = GetHash(). No preamble is needed (GetHash() does not depend on a global the
        // constructor hasn't set yet). Bata uses `#include <chainparams.h>` (angle brackets) so GenesisH0
        // auto-adds <cstdio> + <arith_uint256.h>.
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

        // base58 prefixes. Bata writes `std::vector<unsigned char>(1,N)`; match the exact original RHS
        // literal per network. SECRET_KEY is alignment-padded with five spaces before its RHS.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = {origPubkeyPrefix};",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = {origScriptPrefix};",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] =     {origSecretPrefix};",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // bech32 HRP (Bata carries one per network; patched only when the recipe supplies one).
        if (!string.IsNullOrEmpty(net.Bech32Hrp))
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"bech32_hrp = \"{origBech32}\";",
                $"bech32_hrp = \"{net.Bech32Hrp}\";");
        }

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. Bata uses the SeedSpec6 two-arg ARRAYLEN array form.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // Masternode payments start low so a fresh chain pays masternodes quickly. Regtest already
        // ships 240, so its anchor is null and left untouched. Regex tolerates the tab/space indentation
        // and any trailing comment (main/testnet carry one).
        if (origMasternodeStart is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.nMasternodePaymentsStartBlock\s*=\s*{origMasternodeStart};[^\n]*",
                $"consensus.nMasternodePaymentsStartBlock = {MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture)};");
        }

        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>batad</c>/<c>bata-cli</c>/<c>bata-tx</c>) to the coin
    /// branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c> entries and the
    /// matching per-program automake variable prefixes  -  <c>batad_*</c>, <c>bata_cli_*</c>,
    /// <c>bata_tx_*</c>). The RHS source filenames (<c>bitcoind.cpp</c>, <c>bitcoin-cli.cpp</c>,
    /// <c>*-res.rc</c>) are left untouched so no files move on disk.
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
        m = MakefileProgramRenamer.Rename(m, "bata", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "sha256d",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "Bata is multi-algo, but the genesis IDENTITY hash is the plain sha256d GetHash() that "
                + "every chainparams assert checks; the loop grinds GetHash() against nBits. Only main "
                + "ships a live assert (testnet/regtest asserts are pre-commented). Read the GENESISMINE "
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
        sb.Append("Generated by Forge from Bata ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain (Dash 0.12 MN list on Bitcoin Core 0.17 / FXTC), genesis PoW algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Bata's live PoW is multi-algo (sha256d/scrypt/nist5/lyra2z/x11/x16r selected by `nVersion`),");
        sb.AppendLine("but the genesis **identity** hash is the plain sha256d `GetHash()` that every chainparams assert");
        sb.AppendLine("checks. Genesis is **mined by the daemon on the box**: the self-mining loop grinds `GetHash()`");
        sb.AppendLine("against `nBits`. Only the main network ships a live assert (testnet/regtest asserts are already");
        sb.AppendLine("commented out). On first start main prints a `GENESISMINE` line on stderr  -  pin that hash.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine();
        sb.AppendLine("Bata has THREE networks (main/testnet/regtest) and a SegWit bech32 HRP (bata/testnet1bata/regtest1bata).");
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
