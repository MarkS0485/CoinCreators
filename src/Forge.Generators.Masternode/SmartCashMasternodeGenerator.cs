using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a SmartCash (SMART) Masternode clone. SmartCash is a legacy Dash-0.12-lineage chain
/// (Bitcoin Core ~0.12, no DIP3/BLS  -  the masternode list is the old "SmartNode" list) whose block
/// <c>GetHash()</c> is <b>keccak</b> (SHA-3): <c>block.h</c> returns
/// <c>HashKeccak(BEGIN(nVersion), END(nNonce))</c> unconditionally, so the genesis cannot be mined
/// in managed C#. As with <see cref="ChaincoinMasternodeGenerator"/>, this generator copies the base
/// tree, rewrites the chain identity in <c>src/chainparams.cpp</c> (timestamp, magic bytes, P2P port,
/// base58 prefixes, genesis reward, smartnode-payment start height) per network, and uses
/// <see cref="GenesisH0"/> to turn every genesis-hash assert into a self-mining loop so the daemon
/// mines its own keccak genesis on first start. The result carries an empty genesis dictionary; the
/// real constants are emitted by the daemon on the build box (read the <c>GENESISMINE</c> line from
/// stderr).
/// </summary>
/// <remarks>
/// <para>SmartCash defines THREE network classes (<c>CMainParams</c>/<c>CTestNetParams</c>/
/// <c>CRegTestParams</c>)  -  no devnet. Being Bitcoin Core ~0.12 it carries NO SegWit
/// <c>bech32_hrp</c>, so no HRP is patched.</para>
/// <para>Quirks vs Chaincoin/Dash, all handled below:</para>
/// <list type="bullet">
/// <item>The genesis output script is an EMPTY <c>CScript()</c> (no embedded pubkey), so there is no
/// genesis-pubkey-hex anchor to patch  -  <c>spec.Identity.GenesisPubKeyHex</c> is intentionally unused
/// for SmartCash.</item>
/// <item>The convenience <c>CreateGenesisBlock</c> overload takes an extra trailing
/// <c>extraNonce</c> argument and orders its params <c>(nTime, nNonce, nBits, nVersion,
/// genesisReward, extraNonce)</c>; the per-network call sites pass an <c>extraNonce</c> local, so the
/// genesis call is matched verbatim per network (main has a space before <c>extraNonce</c>,
/// testnet/regtest do not).</item>
/// <item>SmartCash renames masternode->smartnode: the start anchor is
/// <c>consensus.nSmartnodePaymentsStartBlock</c>, and its RHS is the MACRO
/// <c>HF_V1_1_SMARTNODE_HEIGHT</c> (main) / <c>HF_V1_1_SMARTNODE_HEIGHT + 1000</c> (testnet), not an
/// integer literal  -  it is replaced with a low literal so a fresh chain pays smartnodes quickly.
/// Regtest has NO such line, so its anchor is null.</item>
/// <item>The regtest genesis/merkle asserts are COMMENTED OUT in the base, so
/// <see cref="GenesisH0"/> injects only TWO mining loops (main + testnet); regtest already mines its
/// own genesis with no assert to satisfy.</item>
/// </list>
/// <para>SmartCash uses quoted includes (<c>#include "chainparams.h"</c>), so GenesisH0's angle-bracket
/// <c>&lt;chainparams.h&gt;</c> auto-include rules for <c>&lt;cstdio&gt;</c>/<c>&lt;arith_uint256.h&gt;</c>
/// would not fire; the base already <c>#include "arith_uint256.h"</c>, but we ensure <c>&lt;cstdio&gt;</c>
/// for the loop's <c>fprintf</c> against the quoted include form below.</para>
/// </remarks>
public sealed class SmartCashMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literal (single CreateGenesisBlock convenience overload; one global edit).
    // NOTE: SmartCash's typo "Communinty" is verbatim in the base  -  matched exactly so the anchor hits.
    private const string OrigPszTimestamp = "\"SmartCash, Communinty Driven Cash\"";

    // A low smartnode-payment start height so a fresh chain pays smartnodes quickly. SmartCash ships the
    // macro HF_V1_1_SMARTNODE_HEIGHT (main) / + 1000 (testnet); regtest has no such line (anchor null).
    private const int SmartnodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.SmartCash;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.SmartCash;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + smartnode params patched; keccak genesis self-mining injected"));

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

        // One global edit to the shared genesis helper (pszTimestamp). SmartCash's genesis output script
        // is an empty CScript()  -  there is no genesis-pubkey hex to patch, so GenesisPubKeyHex is unused.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        long reward = spec.GenesisRewardSatoshis;

        // Main: genesis call has a SPACE before extraNonce; smartnode start is the bare macro.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0x5c, 0xa1, 0xab, 0x1e], origPort: 9678,
            origGenesisCall: "genesis = CreateGenesisBlock(1496467978, 245887, 0x1e0ffff0, 2, 0 * COIN, extraNonce);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,63); //S",
            origScriptPrefix: "std::vector<unsigned char>(1,18);",
            origSecretPrefix: "std::vector<unsigned char>(1,191);",
            origSmartnodeStart: "consensus.nSmartnodePaymentsStartBlock = HF_V1_1_SMARTNODE_HEIGHT;",
            origFixedSeeds: "pnSeed6_main");

        // Testnet: genesis call has NO space before extraNonce; smartnode start macro has "+ 1000".
        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xcf, 0xfc, 0xbe, 0xea], origPort: 19678,
            origGenesisCall: "genesis = CreateGenesisBlock(1496467978, 420977, 0x1e0ffff0, 2, 0 * COIN,extraNonce);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,65); //T",
            origScriptPrefix: "std::vector<unsigned char>(1,21);",
            origSecretPrefix: "std::vector<unsigned char>(1,193);",
            origSmartnodeStart: "consensus.nSmartnodePaymentsStartBlock = HF_V1_1_SMARTNODE_HEIGHT + 1000;",
            origFixedSeeds: "pnSeed6_test");

        // Regtest: 50 * COIN reward, NO space before extraNonce. No smartnode-start line (anchor null);
        // its fixed seeds are cleared in-source (vFixedSeeds.clear()), so no fixed-seeds anchor either.
        // Its genesis/merkle asserts are commented out, so GenesisH0 does not touch this network.
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 18444,
            origGenesisCall: "genesis = CreateGenesisBlock(1296688602, 2, 0x207fffff, 1, 50 * COIN,extraNonce);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,111);",
            origScriptPrefix: "std::vector<unsigned char>(1,196);",
            origSecretPrefix: "std::vector<unsigned char>(1,239);",
            origSmartnodeStart: null, origFixedSeeds: null);

        // Let the daemon mine its own keccak genesis. GetHash() is keccak unconditionally (HashKeccak over
        // nVersion..nNonce), so no loop preamble is needed  -  grinding nNonce changes GetHash() directly.
        // Only main + testnet carry active hashGenesisBlock asserts (regtest's are commented out), so two
        // loops are injected. The base #include "arith_uint256.h" already, but uses quoted includes, so
        // GenesisH0's <chainparams.h> auto-include for <cstdio> will not fire; we ensure <cstdio> below.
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
        string origPubkeyPrefix, string origScriptPrefix, string origSecretPrefix,
        string? origSmartnodeStart, string? origFixedSeeds)
    {
        // Genesis call: keep the daemon-mined nNonce slot as 0 (the self-mining loop increments it),
        // apply the recipe nTime/nBits/reward, preserve nVersion and the trailing extraNonce local. The
        // merkle/hash asserts are rewritten by GenesisH0. We rebuild the call from the original verbatim
        // string so the exact spacing/extraNonce form is matched once per network.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            BuildGenesisCall(origGenesisCall, net, reward));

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

        // base58 prefixes. SmartCash writes std::vector<unsigned char>(1,N) (Dash form). Match the exact
        // original RHS literal per network (including any trailing "//S"-style comment) so each hits once
        // and the *_V2 / VOTE_KEY variants are left untouched.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = {origPubkeyPrefix}",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = {origScriptPrefix}",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] =     {origSecretPrefix}",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // SmartCash is Bitcoin Core ~0.12  -  NO bech32_hrp anywhere, so nothing to patch for SegWit.

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds, then add
        // the configured ones. SmartCash uses the SeedSpec6 two-arg array form. Only main/testnet carry a
        // vFixedSeeds from a pnSeed6_* array; regtest clears them in-source (no fixed-seeds anchor).
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // Smartnode payments start low so a fresh chain pays smartnodes quickly. SmartCash's RHS is a
        // macro (HF_V1_1_SMARTNODE_HEIGHT [+ 1000]), so the whole assignment is matched verbatim and
        // replaced with a low integer literal. Regtest has no such line (anchor null) and is untouched.
        if (origSmartnodeStart is not null)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                origSmartnodeStart,
                $"consensus.nSmartnodePaymentsStartBlock = {SmartnodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture)};");
        }

        return c;
    }

    /// <summary>
    /// Rebuilds a SmartCash <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward, extraNonce)</c>
    /// call from the original verbatim string: keep <c>nVersion</c> and the trailing <c>extraNonce</c>
    /// argument exactly as the base wrote them (main has a space before <c>extraNonce</c>, testnet/regtest
    /// do not), set <c>nNonce</c> to 0 (the self-mining loop grinds it) and apply the recipe
    /// <c>nTime</c>/<c>nBits</c>/<c>reward</c>.
    /// </summary>
    private static string BuildGenesisCall(string origGenesisCall, NetworkSpec net, long reward)
    {
        // The base call is "CreateGenesisBlock(<nTime>, <nNonce>, <nBits>, <nVersion>, <n> * COIN,[ ]extraNonce);".
        // We replace nTime/nNonce/nBits and the reward (emitting absolute satoshis, NOT "<n> * COIN"),
        // keep nVersion verbatim, and preserve the trailing "extraNonce);" tail exactly  -  main has a space
        // before extraNonce, testnet/regtest do not, so the tail is sliced from after the "* COIN" token.
        int coinIdx = origGenesisCall.IndexOf("* COIN", StringComparison.Ordinal);
        int afterCoin = coinIdx + "* COIN".Length; // points at the ',' before extraNonce
        string tail = origGenesisCall[afterCoin..]; // e.g. ", extraNonce);" or ",extraNonce);"

        // nVersion is the 4th argument (index 3) between '(' and the reward "<n> * COIN".
        int openParen = origGenesisCall.IndexOf('(', StringComparison.Ordinal);
        string argsHead = origGenesisCall[(openParen + 1)..coinIdx]; // "1496467978, 245887, 0x1e0ffff0, 2, 0 "
        string[] parts = argsHead.Split(','); // [0]=nTime [1]=nNonce [2]=nBits [3]=nVersion [4]=reward-coeff
        string nVersion = parts[3].Trim();

        return $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, {nVersion}, {reward.ToString(CultureInfo.InvariantCulture)}{tail}";
    }

    /// <summary>
    /// Renames the autotools program names (<c>smartcashd</c>/<c>smartcash-cli</c>/<c>smartcash-tx</c>)
    /// to the coin branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c>
    /// entries and the matching per-program automake variable prefixes <c>smartcashd_</c>,
    /// <c>smartcash_cli_</c>, <c>smartcash_tx_</c>). The <c>.cpp</c>/<c>.rc</c> source filenames
    /// (e.g. <c>bitcoind.cpp</c>, <c>bitcoind-res.rc</c>) are left untouched  -  the renamed program still
    /// builds from them.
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
        m = MakefileProgramRenamer.Rename(m, "smartcash", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "keccak",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "Read the GENESISMINE line from stderr and pin the printed hash. "
                + "Regtest's genesis asserts are commented out in the base, so only main+testnet self-mine.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "keccak",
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
        sb.Append("Generated by Forge from SmartCash ").Append(spec.BaseVersion)
            .Append("  -  Masternode (SmartNode) chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (keccak `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start main + testnet each print a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine("(Regtest's genesis/merkle asserts are commented out in the base, so it self-mines silently.)");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine("(The genesis output script is empty  -  SmartCash has no embedded genesis pubkey, so none is patched.)");
        sb.AppendLine();
        sb.Append("SmartNodes: `consensus.nSmartnodePaymentsStartBlock` pulled to ")
            .Append(SmartnodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet (base ships the HF_V1_1_SMARTNODE_HEIGHT macro; regtest has no such line) so a fresh chain pays SmartNodes quickly.");
        sb.AppendLine();
        sb.AppendLine("SmartCash has THREE networks (main/testnet/regtest) and NO SegWit bech32 HRP (Bitcoin Core ~0.12, legacy Dash-0.12 SmartNode list, no DIP3/BLS).");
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
