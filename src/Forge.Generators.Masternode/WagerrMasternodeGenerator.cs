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
/// Generates a Wagerr (WGR) clone. Wagerr is a PIVX-lineage Proof-of-Stake coin with legacy
/// (pre-DIP3) masternodes  -  plus Oracle masternodes and a betting/zerocoin layer  -  built from an
/// OLD PIVX/Dash-0.12-era autotools tree (the chainparams still use <c>uint256(...)</c> asserts,
/// inline genesis construction, <c>boost::assign</c> prefixes and a quote-form
/// <c>#include "chainparams.h"</c>). The genesis block (height 0) is a <b>Quark</b> Proof-of-Work
/// block: <c>CBlockHeader::GetHash()</c> dispatches on <c>nVersion</c> and the genesis is
/// <c>nVersion == 1</c> (<c>&lt; 4</c>), so <c>GetHash() == HashQuark(...)</c>. Quark cannot be mined
/// in managed C#, so  -  exactly as with the Dash/Chaincoin/PIVX generators  -  this generator copies the
/// base tree, rewrites the chain identity in <c>src/chainparams.cpp</c> per network, and turns every
/// genesis-hash assert into a self-mining loop so the daemon mines its own Quark genesis on first
/// start. The result carries an empty genesis dictionary; the real constants are emitted by the
/// daemon on the build box (read the <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>Wagerr defines FOUR network classes in <c>chainparams.cpp</c>
/// (<c>CMainParams</c>/<c>CTestNetParams</c>/<c>CRegTestParams</c>/<c>CUnitTestParams</c>); only the
/// three real networks are re-identified (the unit-test params inherit <c>CMainParams</c> and carry
/// no literal identity). <c>CTestNetParams : CMainParams</c> and <c>CRegTestParams : CTestNetParams</c>,
/// so each subclass only overrides what differs  -  regtest carries NO base58 prefixes of its own
/// (it inherits testnet's), so no base58 anchors are applied to the regtest region.</para>
/// <para>This base predates the modern <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c>
/// form that <see cref="GenesisH0"/> targets  -  Wagerr writes the OLD
/// <c>assert(hashGenesisBlock == uint256("0x..."))</c> (no <c>consensus.</c> qualifier, <c>uint256</c>
/// not <c>uint256S</c>). So <see cref="GenesisH0"/> is NOT used here; this generator injects its own
/// Quark self-mining loop by replacing each network's
/// <c>hashGenesisBlock = genesis.GetHash();</c> line with a nonce-grinding loop and dropping the
/// following hash assert plus the single merkle assert.</para>
/// <para>PoS-genesis quirks, handled vs. left to the box:
/// <list type="bullet">
/// <item><b>Genesis reward cap (bad-cb-amount):</b> NOT an issue  -  Wagerr's genesis coinbase output is
/// already <c>nValue = 0 * COIN</c> (inline, no reward argument), so the mined PoW genesis cannot
/// exceed any coinbase ceiling. The recipe reward governs ordinary block subsidy, not genesis, and is
/// not threaded into the genesis here.</item>
/// <item><b>Regtest hard target:</b> NOT needed  -  regtest already ships <c>genesis.nBits = 0x207fffff</c>
/// (the trivial target) and <c>fSkipProofOfWorkCheck = true</c>, so the regtest Quark grind is instant.
/// Mainnet keeps the recipe's nBits (a real Quark grind the daemon does once, like Kobocoin mainnet).</item>
/// <item><b>Height-0 stake-modifier checkpoint:</b> NONE in this base's chainparams (the deterministic
/// stake-modifier maps of modern PIVX/Peercoin are absent here), so nothing to neutralise. The genesis
/// is PoW (<c>nVersion == 1</c>), so reaching height 0 needs no staking.</item>
/// <item><b>Zerocoin/accumulator genesis assert:</b> none gate a fresh genesis here  -  zerocoin only
/// activates at <c>nZerocoinStartHeight</c> (>= 50), well above genesis. (Box-remaining: if Wagerr's
/// betting/zerocoin <c>ConnectBlock</c> rejects the new genesis, that is a deeper Wagerr-specific step,
/// mirroring the Veil note.)</item>
/// </list></para>
/// <para>No SegWit <c>bech32_hrp</c> exists in this base, so none is patched.
/// <c>nStartMasternodePayments</c> here is a Unix <i>timestamp</i> (not a start height), so it is left
/// untouched  -  there is no <c>nMasternodePaymentsStartBlock</c> in this lineage.</para>
/// </remarks>
public sealed class WagerrMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-coinbase literals (the inline genesis builder; one global edit each).
    private const string OrigPszTimestamp =
        "\"RT 15/Feb/2018 12.03 GMT - Soros brands bitcoin nest egg for dictators, but still invests in it\"";

    private const string OrigGenesisOutputHex =
        "046013426db3d877adca7cea18ebeca33e88fafc53ab4040e0fe1bd0429712178c10571dfed6b3f1f19bcff0805cdf1c798e7a84ef0f5e0f4459aabd7e94ced9e6";

    // The line that finalises the genesis hash in EVERY network constructor (occurs exactly 3 times:
    // main/testnet/regtest). We replace it with a Quark self-mining loop that grinds the nonce until
    // GetHash() meets the compact target, prints the result, then re-sets hashGenesisBlock. The loop
    // references only `genesis` (the in-scope CBlock), matching Wagerr's bare `hashGenesisBlock` member.
    private const string OrigHashGenesisLine = "hashGenesisBlock = genesis.GetHash();";

    // Legacy uint256 target form. This tree has NO arith_uint256.h and NO bignum.h (both 404 at this
    // commit); instead `uint256` ITSELF carries SetCompact/GetCompact and the comparison operators, and
    // the base's own CheckProofOfWork uses exactly this pattern:
    //   uint256 bnTarget; bnTarget.SetCompact(nBits, &fNegative, &fOverflow); if (hash > bnTarget) ...
    // So the genesis grind compares genesis.GetHash() (a uint256) directly against a uint256 target. No
    // arith_uint256/UintToArith256 anywhere  -  that header does not exist in this lineage.
    private const string MiningLoop =
        "{ uint256 bnT; bool fN, fO; bnT.SetCompact(genesis.nBits, &fN, &fO); "
        + "while (genesis.GetHash() > bnT) { ++genesis.nNonce; if (genesis.nNonce == 0) { ++genesis.nTime; } } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); hashGenesisBlock = genesis.GetHash(); }";

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Wagerr;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Wagerr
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; Quark genesis self-mining injected (old PIVX/Dash-0.12 assert form)"));

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names rebranded (autotools)"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (quark, daemon-mined on the box)"));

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

        // Two global edits to the inline genesis builder (pszTimestamp + genesis output pubkey hex).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisOutputHex, spec.Identity.GenesisPubKeyHex);

        // CMainParams: sets nTime/nBits/nNonce; carries its own base58 prefixes and pnSeed6_main.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"],
            origMagic: [0x84, 0x2d, 0x61, 0xfd], origPort: 55002,
            patchBits: true,
            origPubkeyPrefix: 73, origScriptPrefix: 63, origSecretPrefix: 199,
            origFixedSeeds: "pnSeed6_main");

        // CTestNetParams : CMainParams  -  overrides nTime + nNonce only (inherits nBits from main, so its
        // genesis call has NO nBits line); has its own base58 prefixes and pnSeed6_test.
        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"],
            origMagic: [0x87, 0x9e, 0xd1, 0x99], origPort: 55004,
            patchBits: false,
            origPubkeyPrefix: 65, origScriptPrefix: 125, origSecretPrefix: 177,
            origFixedSeeds: "pnSeed6_test");

        // CRegTestParams : CTestNetParams  -  overrides nTime + nBits + nNonce; inherits testnet's base58
        // prefixes (no own base58 lines), and clears seeds itself (no fixed-seeds anchor). Its nBits is
        // already 0x207fffff (trivial) and fSkipProofOfWorkCheck=true, so the grind is instant; we still
        // apply the recipe nBits so the regtest target follows the recipe.
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"],
            origMagic: [0x12, 0x76, 0xa1, 0xfa], origPort: 55006,
            patchBits: true,
            origPubkeyPrefix: null, origScriptPrefix: null, origSecretPrefix: null,
            origFixedSeeds: null);

        // Quote-include base: inject the headers the mining loop needs (GenesisH0 is not used here).
        c = EnsureMiningIncludes(c);

        // Inject the Quark self-mining loop for every network and drop the genesis asserts.
        c = InjectWagerrGenesisMining(c);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net,
        byte[] origMagic, int origPort, bool patchBits,
        int? origPubkeyPrefix, int? origScriptPrefix, int? origSecretPrefix,
        string? origFixedSeeds)
    {
        // Genesis nTime (every network constructor sets its own `genesis.nTime = N;`).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"genesis\.nTime\s*=\s*\d+;",
            $"genesis.nTime = {net.NTime.ToString(CultureInfo.InvariantCulture)};");

        // Genesis nBits  -  only main and regtest set it explicitly (testnet inherits main's).
        if (patchBits)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"genesis\.nBits\s*=\s*0x[0-9a-fA-F]+;",
                $"genesis.nBits = {net.NBits};");
        }

        // Genesis nNonce: zero it so the injected self-mining loop grinds from 0.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"genesis\.nNonce\s*=\s*\d+;",
            "genesis.nNonce = 0;");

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

        // base58 prefixes. Wagerr writes `std::vector<unsigned char>(1, N)` (comma + space) with inline
        // comments. Regtest inherits testnet's prefixes (no own lines), so its anchors are null.
        if (origPubkeyPrefix is { } pub)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, {pub.ToString(CultureInfo.InvariantCulture)});",
                $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, {net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        }

        if (origScriptPrefix is { } scr)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, {scr.ToString(CultureInfo.InvariantCulture)});",
                $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, {net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        }

        if (origSecretPrefix is { } sec)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, {sec.ToString(CultureInfo.InvariantCulture)});",
                $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, {net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");
        }

        // Seed nodes: when configured, drop the base's compiled fixed seeds (Wagerr's old
        // `convertSeed6(vFixedSeeds, <var>, ARRAYLEN(<var>));` form) AND its DNS seeds, then add the
        // configured ones. Only main/testnet carry a convertSeed6 call; regtest already clears seeds.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"convertSeed6(vFixedSeeds, {origFixedSeeds}, ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        return c;
    }

    /// <summary>
    /// Injects the Quark self-mining loop for every network. This base predates the modern
    /// <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> form, so <see cref="GenesisH0"/>
    /// cannot be used. Each network constructor finalises the genesis with
    /// <c>hashGenesisBlock = genesis.GetHash();</c> (exactly 3 occurrences: main/testnet/regtest); we
    /// replace each with a nonce-grinding loop that meets the compact target, prints
    /// <c>GENESISMINE ...</c> and re-sets <c>hashGenesisBlock</c>. The original
    /// <c>assert(hashGenesisBlock == uint256("0x..."))</c> (3x) and the single
    /// <c>assert(genesis.hashMerkleRoot == uint256("0x..."))</c> must then be dropped, because the
    /// coinbase identity (and so both hashes) change once the timestamp/pubkey are patched.
    /// </summary>
    private static string InjectWagerrGenesisMining(string c)
    {
        // Replace the three hashGenesisBlock finalisation lines with the mining loop.
        var hashRx = new Regex(@"hashGenesisBlock = genesis\.GetHash\(\);", RegexOptions.None, TimeSpan.FromSeconds(5));
        int hashCount = hashRx.Count(c);
        if (hashCount != 3)
        {
            throw new InvalidOperationException(
                $"expected exactly 3 `{OrigHashGenesisLine}` lines (main/testnet/regtest), found {hashCount}  -  wrong base or already patched.");
        }

        c = hashRx.Replace(c, MiningLoop);

        // Drop the genesis-hash asserts (old uint256("0x...") form), 3 networks.
        var hashAssertRx = new Regex(
            @"[ \t]*assert\(hashGenesisBlock == uint256\(""0x[0-9a-fA-F]+""\)\);\r?\n",
            RegexOptions.None, TimeSpan.FromSeconds(5));
        int assertCount = hashAssertRx.Count(c);
        if (assertCount != 3)
        {
            throw new InvalidOperationException(
                $"expected exactly 3 `assert(hashGenesisBlock == uint256(\"0x...\"))` lines, found {assertCount}  -  wrong base or already patched.");
        }

        c = hashAssertRx.Replace(c, string.Empty);

        // Drop the single merkle assert (only CMainParams carries it; the merkle root changes with the
        // patched coinbase). Tolerate its presence count of 1; if the base ever adds more, drop them all.
        var merkleAssertRx = new Regex(
            @"[ \t]*assert\(genesis\.hashMerkleRoot == uint256\(""0x[0-9a-fA-F]+""\)\);\r?\n",
            RegexOptions.None, TimeSpan.FromSeconds(5));
        c = merkleAssertRx.Replace(c, string.Empty);

        return c;
    }

    /// <summary>
    /// Injects the single header the self-mining loop needs after Wagerr's quote-form
    /// <c>#include "chainparams.h"</c>: <c>&lt;cstdio&gt;</c> (a standard-library header for
    /// <c>fprintf</c>). Crucially this base has <b>NO</b> <c>arith_uint256.h</c> and <b>NO</b>
    /// <c>bignum.h</c>  -  both 404 at this commit (this is an old PIVX/Dash-0.12-era tree that predates the
    /// <c>arith_uint256</c>/<c>UintToArith256</c> split). The compact-target API lives directly on
    /// <c>uint256</c> here (<c>uint256::SetCompact</c>/<c>GetCompact</c> plus the comparison operators),
    /// exactly as the base's own <c>CheckProofOfWork</c> uses it
    /// (<c>uint256 bnTarget; bnTarget.SetCompact(nBits, &amp;fNeg, &amp;fOver); if (hash &gt; bnTarget)...</c>),
    /// and <c>uint256.h</c> is already reachable via <c>chainparams.h</c>. So the mining loop needs no
    /// extra arithmetic header at all  -  adding <c>"arith_uint256.h"</c> would itself be the
    /// <c>fatal error: arith_uint256.h: No such file or directory</c>. We add only <c>&lt;cstdio&gt;</c>
    /// for <c>fprintf</c>, guarding against a duplicate.
    /// </summary>
    private static string EnsureMiningIncludes(string c)
    {
        if (c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include \"chainparams.h\"",
            "#include \"chainparams.h\"\n#include <cstdio>");
    }

    /// <summary>
    /// Renames the autotools program triple (<c>wagerrd</c>/<c>wagerr-cli</c>/<c>wagerr-tx</c>) to the
    /// coin branding via <see cref="MakefileProgramRenamer"/> (the <c>bin_PROGRAMS</c> entries and the
    /// per-program automake variable prefixes <c>wagerrd_*</c>/<c>wagerr_cli_*</c>/<c>wagerr_tx_*</c>).
    /// The build then emits <c>{binaryName}d</c> as the daemon; the existing <c>wagerrd.cpp</c> etc.
    /// source filenames still drive the renamed programs.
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
        m = MakefileProgramRenamer.Rename(m, "wagerr", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "quark",
            ["note"] = "Genesis is mined by the daemon on first start (self-mining loop). Wagerr's genesis "
                + "is nVersion==1, so CBlockHeader::GetHash() == HashQuark(...). The injected loop grinds "
                + "nNonce until GetHash() meets the compact target, then prints GENESISMINE on stderr. The "
                + "genesis coinbase output is 0 * COIN (no reward to cap). Regtest already uses 0x207fffff "
                + "(+ fSkipProofOfWorkCheck), so its grind is instant; mainnet does a one-time real grind. "
                + "Read the GENESISMINE line and pin the printed hash for production checkpoints.",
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
                ["minedBy"] = "daemon",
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
        sb.Append("Generated by Forge from Wagerr ").Append(spec.BaseVersion)
            .Append("  -  PIVX-lineage masternode chain (legacy + Oracle masternodes, betting/zerocoin), ")
            .Append("genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (Quark `GetHash()` cannot be mined in C#).");
        sb.AppendLine("The genesis is `nVersion == 1`, so `CBlockHeader::GetHash() == HashQuark(...)`. On first");
        sb.AppendLine("start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("This is an OLD PIVX/Dash-0.12 lineage: `uint256(\"0x..\")` asserts, inline genesis,");
        sb.AppendLine("quote-form includes, no SegWit bech32, no DIP3. The genesis coinbase output is 0 (no");
        sb.AppendLine("reward to cap). Regtest already ships the trivial 0x207fffff target + fSkipProofOfWorkCheck.");
        sb.AppendLine("`nStartMasternodePayments` is a Unix timestamp (not a start height) and is left untouched.");
        sb.AppendLine();
        sb.AppendLine("FOUR network classes exist (main/testnet/regtest/unittest); only the three real networks");
        sb.AppendLine("are re-identified. Regtest inherits testnet's base58 prefixes.");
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
