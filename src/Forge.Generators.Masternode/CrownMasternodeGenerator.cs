using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Crown (CRW) Masternode/Systemnode clone. Crown is a VERY old Bitcoin-Core-0.10/0.12-era,
/// Dash-lineage tree (boost.assign base58 prefixes, <c>CBigNum</c>/<c>arith_uint256</c> PoW limit, a
/// member <c>hashGenesisBlock</c> rather than <c>consensus.hashGenesisBlock</c>, and a genesis that is
/// built INLINE inside each <c>CChainParams</c> constructor for main/testnet/regtest  -  only the devnet
/// uses the <c>CreateGenesisBlock(...)</c> helper). Its genesis <c>GetHash()</c> is plain SHA-256d, but
/// to stay uniform with the rest of the Masternode family (and because the inline-build merkle root
/// changes the moment the coinbase identity is patched) this generator does NOT mine in managed C#:
/// it copies the base tree, rewrites the chain identity in <c>src/chainparams.cpp</c> per network
/// (timestamp, genesis output pubkey, magic bytes, P2P port, base58 prefixes, genesis reward,
/// inline genesis nTime/nBits/nNonce), and injects a self-mining loop so <c>crownd</c> mines its own
/// genesis on first start. The result carries an empty genesis dictionary; the real constants are
/// emitted by the daemon on the build box (read the <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para><b>Network count.</b> Crown declares FIVE <c>CChainParams</c> classes:
/// <c>CMainParams</c> / <c>CTestNetParams</c> (inherits <c>CMainParams</c>) / <c>CDevNetParams</c> /
/// <c>CRegTestParams</c> (inherits <c>CTestNetParams</c>) / <c>CUnitTestParams</c>. Functionally there
/// are four networks plus a unit-test harness. The recipe supplies the three canonical networks
/// (main/testnet/regtest); Crown's extra devnet and unittest are left at their base identity (they are
/// developer-only and never shipped to wallet users).</para>
/// <para><b>Genesis assert form (the big quirk).</b> Crown's asserts are
/// <c>assert(hashGenesisBlock == uint256S("0x..."))</c>  -  a <i>member</i> field, NOT
/// <c>consensus.hashGenesisBlock</c>. <see cref="GenesisH0.InjectMiningLoops"/> only matches the modern
/// <c>consensus.hashGenesisBlock</c> form, so it CANNOT be used here. This generator therefore injects
/// its own Crown-shaped mining loop (grinds <c>genesis.nNonce</c>, sets the member <c>hashGenesisBlock</c>)
/// via a regex matching Crown's exact assert text, and drops the matching merkle asserts.</para>
/// <para><b>Inline genesis.</b> <c>CMainParams</c> builds the coinbase tx and sets
/// <c>genesis.nTime/nBits/nNonce</c> inline; <c>CTestNetParams</c> inherits that block and only
/// re-assigns <c>genesis.nTime</c>/<c>genesis.nNonce</c> (it keeps the main <c>nBits</c>);
/// <c>CRegTestParams</c> re-assigns <c>genesis.nTime/nBits/nNonce</c> inline. The devnet uses the
/// <c>CreateGenesisBlock</c> helper and is intentionally not re-timed (left at the base devnet identity).</para>
/// <para><b>base58.</b> boost.assign <c>list_of(0xNN)(0xNN)...convert_to_container&lt;std::vector&lt;unsigned char&gt; &gt;()</c>
/// MULTI-byte prefixes for PUBKEY/SCRIPT (Crown's 2-3-byte 'CRW'/'CRM' scheme), and
/// <c>std::vector&lt;unsigned char&gt;(1,NN)</c> for SECRET_KEY. The recipe carries a single-byte prefix
/// per field, so this generator rewrites all three to the single-byte <c>std::vector</c> form (which is
/// valid wherever <c>list_of</c> was)  -  the clone gets a normal single-byte address scheme.</para>
/// <para><b>Masternode anchor.</b> Crown has no <c>nMasternodePaymentsStartBlock</c>; it uses a UNIX
/// <i>timestamp</i> gate <c>nStartMasternodePayments</c>. It is pulled back to the unix epoch (0) on
/// main/testnet so a fresh chain pays masternodes (and systemnodes  -  Crown's second tier shares the
/// same gate) from genesis. Regtest inherits testnet's value and is left untouched.</para>
/// <para><b>No bech32.</b> Crown predates SegWit; there is no <c>bech32_hrp</c> to patch.</para>
/// <para><b>Binary base.</b> Autotools ships <c>crownd</c> / <c>crown-cli</c> / <c>crown-tx</c>
/// (program prefix <c>crown</c>).</para>
/// </remarks>
public sealed class CrownMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper / inline literals (each occurs in BOTH the CreateGenesisBlock helper and the
    // inline CMainParams coinbase build, so a global "replace all" is used rather than ReplaceGlobalOnce).
    private const string OrigPszTimestamp = "\"The inception of Crowncoin 10/Oct/2014\"";

    private const string OrigGenesisOutputHex =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    // Crown gates masternode (and systemnode) payments on a UNIX timestamp, not a block height. Pull it
    // to the epoch so a fresh chain pays its node tiers from genesis. Regtest inherits testnet, so null.
    private const string MasternodePaymentsStartTimestamp = "0";

    // Crown's member-field genesis asserts (NOT consensus.hashGenesisBlock  -  GenesisH0 can't match these).
    private static readonly Regex GenesisHashAssert =
        new(@"assert\(hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);", RegexOptions.Compiled);

    private static readonly Regex MerkleAssert =
        new(@"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);", RegexOptions.Compiled);

    // The Crown-shaped mining loop. References only `genesis` (a member of CChainParams) and the member
    // `hashGenesisBlock`; both exist in every Crown chainparams constructor scope. Crown's block GetHash()
    // is SHA-256d, so grinding nNonce moves the hash directly  -  no preamble needed.
    private const string MiningLoop =
        "{ arith_uint256 bnT; bool fN, fO; bnT.SetCompact(genesis.nBits, &fN, &fO); "
        + "while (UintToArith256(genesis.GetHash()) > bnT) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); hashGenesisBlock = genesis.GetHash(); }";

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Crown;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Crown;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + masternode/systemnode payment gate patched; inline SHA-256d genesis self-mining injected (Crown member-assert form)"));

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
            return new GenerationResult(
                false, files, [Diagnostic.Error("genesis", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void PatchChainParams(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // pszTimestamp + genesis output pubkey hex each appear TWICE (the CreateGenesisBlock helper used
        // by devnet AND the inline CMainParams coinbase build), so replace every occurrence.
        c = ReplaceAllFailLoud(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = ReplaceAllFailLoud(c, OrigGenesisOutputHex, spec.Identity.GenesisPubKeyHex);

        long reward = spec.GenesisRewardSatoshis;

        // --- CMainParams: inline genesis (nTime/nBits/nNonce as member assignments) ---
        c = PatchMainNetwork(c, spec.Networks["main"], reward);

        // --- CTestNetParams (inherits CMainParams): only nTime/nNonce are re-assigned inline; nBits is
        // inherited from main, so there is NO testnet nBits assignment to patch. Magic/port/base58 differ. ---
        c = PatchTestNetNetwork(c, spec.Networks["testnet"], reward);

        // --- CRegTestParams (inherits CTestNetParams): nTime/nBits/nNonce re-assigned inline. ---
        c = PatchRegTestNetwork(c, spec.Networks["regtest"]);

        // Inject the Crown-shaped self-mining loop for every member-assert genesis (main/testnet/devnet/
        // regtest each carry one). GenesisH0 cannot be used: Crown uses `assert(hashGenesisBlock == ...)`
        // not `assert(consensus.hashGenesisBlock == ...)`. Merkle asserts are dropped (the merkle root
        // changes once the coinbase identity is patched).
        int injected = GenesisHashAssert.Count(c);
        if (injected == 0)
        {
            throw new InvalidOperationException(
                "no `assert(hashGenesisBlock == uint256S(\"0x...\"))` found  -  wrong base or already patched.");
        }

        c = GenesisHashAssert.Replace(c, _ => MiningLoop);
        c = MerkleAssert.Replace(c, _ => "/* merkle assert removed for mining */");

        // The mining loop uses arith_uint256/UintToArith256 and fprintf. Crown's chainparams.cpp already
        // includes <limits> and pulls arith_uint256 (it uses ~arith_uint256(0) in the same file), but it
        // does NOT include <cstdio>. Crown uses the quoted include form `#include "chainparams.h"`.
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(
                c,
                "#include \"chainparams.h\"",
                "#include \"chainparams.h\"\n#include <cstdio>");
        }

        File.WriteAllText(path, c);
    }

    /// <summary>Patches CMainParams: magic, port, inline genesis nTime/nBits/nNonce, base58 prefixes.</summary>
    private static string PatchMainNetwork(string c, NetworkSpec net, long reward)
    {
        const string region = "class CMainParams";

        c = PatchMagicAndPort(c, region, net, origMagic: [0xb8, 0xeb, 0xb3, 0xdf], origPort: 9340);

        // Inline genesis: keep nNonce at 0 (the self-mining loop grinds it), apply recipe nTime/nBits.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "genesis.nTime    = 1412760826;",
            $"genesis.nTime    = {net.NTime.ToString(CultureInfo.InvariantCulture)};");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "genesis.nBits    = 0x1d00ffff;",
            $"genesis.nBits    = {net.NBits};");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "genesis.nNonce   = 1612467894;",
            "genesis.nNonce   = 0;");

        // Inline coinbase reward (CMainParams sets `txNew.vout[0].nValue = 10 * COIN;`).
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "txNew.vout[0].nValue = 10 * COIN;",
            $"txNew.vout[0].nValue = {reward.ToString(CultureInfo.InvariantCulture)};");

        // base58 (boost.assign list_of multi-byte -> single-byte std::vector form, matching the recipe).
        c = PatchBase58Main(c, region, net);

        // Masternode/systemnode payment gate (unix timestamp) -> epoch so node tiers pay from genesis.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"nStartMasternodePayments = 1403728576;[^\n]*",
            $"nStartMasternodePayments = {MasternodePaymentsStartTimestamp};");

        return c;
    }

    /// <summary>Patches CTestNetParams: magic, port, inline nTime/nNonce (no nBits override), base58.</summary>
    private static string PatchTestNetNetwork(string c, NetworkSpec net, long reward)
    {
        const string region = "class CTestNetParams";

        c = PatchMagicAndPort(c, region, net, origMagic: [0x0f, 0x18, 0x0e, 0x06], origPort: 19340);

        // Testnet only re-assigns nTime/nNonce inline (nBits inherited from CMainParams). The recipe
        // testnet nBits cannot be applied without adding a new statement, so it is NOT patched here; the
        // testnet difficulty therefore tracks main's nBits (acceptable for a demo testnet). nNonce -> 0.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "genesis.nTime    = 1412760826;",
            $"genesis.nTime    = {net.NTime.ToString(CultureInfo.InvariantCulture)};");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "genesis.nNonce   = 1612467894;",
            "genesis.nNonce   = 0;");

        c = PatchBase58TestNet(c, region, net);

        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"nStartMasternodePayments = 1420837558;[^\n]*",
            $"nStartMasternodePayments = {MasternodePaymentsStartTimestamp};");

        return c;
    }

    /// <summary>Patches CRegTestParams: magic, port, inline nTime/nBits/nNonce.</summary>
    private static string PatchRegTestNetwork(string c, NetworkSpec net)
    {
        const string region = "class CRegTestParams";

        c = PatchMagicAndPort(c, region, net, origMagic: [0xfb, 0xae, 0xc6, 0xdf], origPort: 19445);

        c = PatchSetEngine.ReplaceInRegion(c, region,
            "genesis.nTime = 1296688602;",
            $"genesis.nTime = {net.NTime.ToString(CultureInfo.InvariantCulture)};");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "genesis.nBits = 0x207fffff;",
            $"genesis.nBits = {net.NBits};");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "genesis.nNonce = 1;",
            "genesis.nNonce = 0;");

        // Regtest inherits CTestNetParams's base58 prefixes and masternode gate; nothing else to patch.
        return c;
    }

    /// <summary>Patches the four pchMessageStart bytes and nDefaultPort within a region.</summary>
    private static string PatchMagicAndPort(string c, string region, NetworkSpec net, byte[] origMagic, int origPort)
    {
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]:x2};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        return c;
    }

    // base58 prefixes: replace Crown's boost.assign list_of multi-byte RHS (and the SECRET_KEY
    // std::vector form) with a single-byte std::vector form driven by the recipe.
    private static string PatchBase58Main(string c, string region, NetworkSpec net)
    {
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "base58Prefixes[PUBKEY_ADDRESS] = list_of(0x01)(0x75)(0x07).convert_to_container<std::vector<unsigned char> >();",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "base58Prefixes[SCRIPT_ADDRESS] = list_of(0x01)(0x74)(0xF1).convert_to_container<std::vector<unsigned char> >();",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "base58Prefixes[SECRET_KEY]     = std::vector<unsigned char>(1,128);",
            $"base58Prefixes[SECRET_KEY]     = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");
        return c;
    }

    private static string PatchBase58TestNet(string c, string region, NetworkSpec net)
    {
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "base58Prefixes[PUBKEY_ADDRESS] = list_of(0x01)(0x7A)(0xCD)(0x67).convert_to_container<std::vector<unsigned char> >();",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "base58Prefixes[SCRIPT_ADDRESS] = list_of(0x01)(0x7A)(0xCD)(0x51).convert_to_container<std::vector<unsigned char> >();",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "base58Prefixes[SECRET_KEY]     = std::vector<unsigned char>(1,239);",
            $"base58Prefixes[SECRET_KEY]     = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");
        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>crownd</c>/<c>crown-cli</c>/<c>crown-tx</c>) to the coin
    /// branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c> entries and the
    /// per-program automake variable prefixes <c>crownd_*</c>/<c>crown_cli_*</c>/<c>crown_tx_*</c>). The
    /// internal static libraries keep their <c>libbitcoin_*</c> names  -  those are not programs and need
    /// no rename.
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
        m = MakefileProgramRenamer.Rename(m, "crown", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "sha256d",
            ["note"] = "Genesis is mined by the daemon on first start (Crown-shaped self-mining loop, "
                + "member hashGenesisBlock assert form). Read the GENESISMINE line from stderr and pin "
                + "the printed hash. NOTE: testnet nBits is inherited from main (Crown's testnet ctor "
                + "does not re-assign genesis.nBits), so the recipe testnet nBits is not applied.",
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
        sb.Append("Generated by Forge from Crown ").Append(spec.BaseVersion)
            .Append("  -  Masternode/Systemnode chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Crown is a VERY old Bitcoin-Core-0.10/0.12-era, Dash-lineage tree. Its genesis is built");
        sb.AppendLine("**inline** in each chainparams constructor (only devnet uses the CreateGenesisBlock helper),");
        sb.AppendLine("and its asserts use the member form `assert(hashGenesisBlock == uint256S(\"0x...\"))` rather");
        sb.AppendLine("than `consensus.hashGenesisBlock`, so a Crown-specific self-mining loop is injected.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box**. On first start each network prints a");
        sb.AppendLine("`GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Crown has TWO node tiers (Masternode + Systemnode); both share the `nStartMasternodePayments`");
        sb.AppendLine("UNIX-timestamp gate, pulled to 0 on main/testnet so a fresh chain pays both tiers from genesis.");
        sb.AppendLine();
        sb.AppendLine("Crown has FOUR networks (main/testnet/devnet/regtest) plus a unittest harness; the recipe");
        sb.AppendLine("patches main/testnet/regtest. Devnet/unittest keep their base identity. There is NO bech32 HRP.");
        sb.AppendLine();
        sb.AppendLine("Caveat: Crown's testnet constructor inherits `genesis.nBits` from main and never re-assigns it,");
        sb.AppendLine("so the recipe's testnet nBits is NOT applied  -  testnet difficulty tracks main.");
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

    /// <summary>Replaces every occurrence of <paramref name="target"/>, failing loud if none are found.</summary>
    private static string ReplaceAllFailLoud(string content, string target, string replacement)
    {
        if (!content.Contains(target, StringComparison.Ordinal))
        {
            throw new PatchAnchorException($"anchor [{target}] not found in chainparams.cpp");
        }

        return content.Replace(target, replacement, StringComparison.Ordinal);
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
