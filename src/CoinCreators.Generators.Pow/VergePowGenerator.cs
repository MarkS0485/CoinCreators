using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Verge (XVG, formerly DogecoinDark) clone. Verge is a Bitcoin/Litecoin-derived
/// <b>autotools</b> chain whose chain parameters live in <c>src/chainparams.cpp</c> and whose
/// binaries (<c>verged</c>/<c>verge-cli</c>/<c>verge-tx</c>) are named in <c>src/Makefile.am</c>.
/// It is <b>multi-algo</b> (scrypt/x17/lyra2rev2/myr-groestl/blake2s); the genesis is mined with the
/// first algorithm, <b>Scrypt</b>. Like Litecoin this is a <b>compile-and-mine</b> generator: each
/// genesis assert in <c>chainparams.cpp</c> is rewritten into a loop that grinds the nonce until the
/// block's own PoW hash meets target, prints the result, and re-pins
/// <c>consensus.hashGenesisBlock</c> — the daemon mines its own genesis on first start.
/// </summary>
/// <remarks>
/// <para>
/// <b>The Verge twist: <c>GetHash()</c> IS the Scrypt PoW hash.</b> Verge's
/// <c>CBlockHeader::GetHash()</c> does not return the SHA-256d header hash. It returns the cached
/// <c>this->hash</c> if set, otherwise <c>GetPoWHash(ALGO_SCRYPT)</c> = <c>scrypt_1024_1_1_256</c>.
/// So <c>consensus.hashGenesisBlock</c> already equals the Scrypt hash, and the daemon's PoW check
/// (<c>CheckProofOfWork(block.GetPoWHash(block.GetAlgo()), …)</c>) compares the same Scrypt hash.
/// The grind therefore targets <c>GetPoWHash(ALGO_SCRYPT)</c> directly. On testnet/regtest Verge's
/// <c>CheckProofOfWork</c> short-circuits when <c>hash == hashGenesisBlock</c>, and on regtest the
/// max-difficulty target (<c>0x207fffff</c>) is met by the very first nonce, so the grind is trivial
/// there; on mainnet (<c>0x1e0fffff</c>) it does real work. Either way the loop is correct.
/// </para>
/// <para>
/// <b>Hash-cache hazard.</b> <c>GetHash()</c> memoises into the <c>this->hash</c> member on first
/// call, and the base source already has <c>consensus.hashGenesisBlock = genesis.GetHash();</c>
/// <i>before</i> the assert — which caches the stale (nonce-0) hash. The mining loop therefore calls
/// <c>genesis.hash.SetNull()</c> before grinding (so the cache cannot mask nonce changes) and again
/// after, then re-reads <c>genesis.GetHash()</c> to cache and pin the mined hash. The grind itself
/// uses <c>GetPoWHash(ALGO_SCRYPT)</c>, which never caches.
/// </para>
/// <para>
/// <b>No genesis output pubkey.</b> Unlike Bitcoin/Litecoin, Verge's genesis coinbase output is
/// <c>txNew.vout[0].SetEmpty()</c> — there is no embedded pubkey, so the recipe's
/// <c>genesisPubKeyHex</c> is not used. The coinbase text (<c>pszTimestamp</c>) lives in the inner
/// <c>CreateGenesisBlock</c> helper as two literals (mainnet <c>"Name: Dogecoin Dark"</c> and
/// testnet/regtest <c>"VERGE TESTNET"</c>); both are rebranded to the recipe timestamp.
/// </para>
/// <para>
/// <b>CreateGenesisBlock signature.</b> The public helper is
/// <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, bool isTestnet = false)</c> — nBits is the
/// THIRD argument. Mainnet calls it with four args; testnet/regtest pass a trailing <c>true</c>.
/// Each call is rewritten with the recipe's nTime/nBits and nNonce reset to 0 (the loop grinds it).
/// </para>
/// <para>
/// The merkle asserts are dropped (the daemon-mined block carries the genuine merkle root, which
/// changes anyway because the coinbase timestamp changed). The stale per-network genesis checkpoint
/// (height 0 → old hash) is cleared so a fresh chain validates; <c>chainparams.cpp</c> already
/// includes <c>&lt;arith_uint256.h&gt;</c>, and <c>&lt;cstdio&gt;</c>/<c>&lt;map&gt;</c> are ensured
/// for the loop's <c>fprintf</c> and per-process nonce cache.
/// </para>
/// </remarks>
public sealed class VergePowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";

    private const string OrigPszTimestampMain = "\"Name: Dogecoin Dark\"";
    private const string OrigPszTimestampTest = "\"VERGE TESTNET\"";

    // Verge-specific genesis mining loop. Grinds the SCRYPT PoW hash (GetPoWHash(ALGO_SCRYPT)) until
    // it meets target, then clears the GetHash() memo and pins the mined hash as hashGenesisBlock.
    // References only `genesis`/`consensus`, which exist in every chainparams network scope. A
    // function-local static cache keyed by (nBits,nTime) memoises the mined nonce so the repeated
    // CMainParams construction (SelectParams + SetupServerArgs) re-uses the first mine instead of
    // re-grinding (and re-printing). The comparison is on UintToArith256(GetPoWHash(ALGO_SCRYPT)) —
    // the same hash CheckProofOfWork validates — so the mined genesis passes the daemon's own PoW
    // check. ALGO_SCRYPT is enum value 0 in primitives/block.h.
    private const string MiningLoop =
        "{ static std::map<std::pair<uint32_t,uint32_t>,std::pair<uint32_t,uint256>> ccCache; "
        + "auto ccKey = std::make_pair(genesis.nBits, genesis.nTime); auto ccIt = ccCache.find(ccKey); "
        + "if (ccIt != ccCache.end()) { genesis.nNonce = ccIt->second.first; genesis.hash.SetNull(); consensus.hashGenesisBlock = ccIt->second.second; } "
        + "else { arith_uint256 bnTarget; bool fNeg, fOver; bnTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "genesis.hash.SetNull(); "
        + "while (UintToArith256(genesis.GetPoWHash(ALGO_SCRYPT)) > bnTarget) { ++genesis.nNonce; } "
        + "genesis.hash.SetNull(); consensus.hashGenesisBlock = genesis.GetHash(); "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u powhash=%s hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetPoWHash(ALGO_SCRYPT).ToString().c_str(), "
        + "genesis.GetHash().ToString().c_str(), genesis.hashMerkleRoot.ToString().c_str()); "
        + "ccCache[ccKey] = std::make_pair(genesis.nNonce, consensus.hashGenesisBlock); } }";

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Verge;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Verge
            && string.Equals(spec.Algorithm, "scrypt", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + Scrypt genesis self-mining injected (multi-algo)"));

            PatchBinaryNames(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (scrypt, daemon-mined)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box (Scrypt), not in C#: no constants to return.
            return new GenerationResult(
                true, files, [], new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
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

        // 1. Coinbase timestamp: rebrand both literals in the inner CreateGenesisBlock helper.
        string psz = CppString(spec.Identity.PszTimestamp);
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestampMain, psz);
        // Testnet/regtest literal: rebrand only if distinct from the (already-replaced) mainnet text.
        if (!string.Equals(OrigPszTimestampTest, psz, StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestampTest, psz);
        }

        // 2. Per-network identity. Verge signature: CreateGenesisBlock(nTime, nNonce, nBits, nVersion[, isTestnet]).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], spec,
            origMagic: [0xf7, 0xa7, 0x7e, 0xff], origPort: 21102, origBech32Hrp: "vg",
            origPubkey: 30, origScript: 33, origSecret: 158, isTestnet: false,
            origGenesisCall: "genesis = CreateGenesisBlock(1412878964, 1473191, 0x1e0fffff, 1);");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], spec,
            origMagic: [0xcd, 0xf2, 0xc0, 0xef], origPort: 21104, origBech32Hrp: "vt",
            origPubkey: 115, origScript: 198, origSecret: 243, isTestnet: true,
            origGenesisCall: "genesis = CreateGenesisBlock(1462058066, 2, 0x1e0fffff, 1, true);");

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], spec,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 31102, origBech32Hrp: "vgrt",
            origPubkey: 111, origScript: 196, origSecret: 239, isTestnet: true,
            origGenesisCall: "genesis = CreateGenesisBlock(1462058066, 2, 0x1e0fffff, 1, true);");

        // 3. Ensure headers the mining loop needs. <arith_uint256.h> is already present in Verge;
        //    ensure <cstdio> (fprintf) and <map>/<utility> (the static nonce cache) regardless.
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        // 4. Genesis: rewrite each hashGenesisBlock assert into the Scrypt mining loop, and drop the
        //    merkle asserts (the daemon-mined block carries the genuine merkle root, which changes
        //    because the coinbase timestamp changed). Fail loud if the canonical assert form is gone.
        c = InjectScryptMiningLoops(c);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Rewrites every <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> into the Verge
    /// Scrypt mining loop, and removes the <c>hashMerkleRoot</c> asserts. One loop per network.
    /// </summary>
    private static string InjectScryptMiningLoops(string c)
    {
        var hashAssert = new Regex(
            @"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
            RegexOptions.None, TimeSpan.FromSeconds(5));
        var merkleAssert = new Regex(
            @"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
            RegexOptions.None, TimeSpan.FromSeconds(5));

        int count = hashAssert.Count(c);
        if (count == 0)
        {
            throw new InvalidOperationException(
                "no `assert(consensus.hashGenesisBlock == uint256S(\"0x...\"))` found — wrong base or already patched.");
        }

        c = hashAssert.Replace(c, _ => MiningLoop);
        c = merkleAssert.Replace(c, _ => "/* merkle assert removed for mining */");
        return c;
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, CoinSpec spec,
        byte[] origMagic, int origPort, string origBech32Hrp,
        int origPubkey, int origScript, int origSecret, bool isTestnet, string origGenesisCall)
    {
        long reward = spec.GenesisRewardSatoshis;

        // Genesis call: reset nNonce to 0 (loop grinds it), apply recipe nTime/nBits. Verge's helper
        // takes no genesisReward argument (the coinbase output is SetEmpty), so reward is not passed.
        string trailing = isTestnet ? ", true" : string.Empty;
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1{trailing});");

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

        // base58 prefixes. Verge writes `std::vector<unsigned char>(1,N)` (no spacing before the digit).
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{origPubkey.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{origScript.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{origSecret.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // bech32 HRP.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"bech32_hrp = \"{origBech32Hrp}\";",
            $"bech32_hrp = \"{net.Bech32Hrp}\";");

        // Clear the stale height-0 genesis checkpoint (old hash) so a fresh chain validates. Regtest
        // already has an empty checkpoint set; main/testnet carry a `{ 0, uint256S("0x<oldgenesis>")}`
        // entry. Drop it where present (no-op otherwise).
        c = ClearGenesisCheckpoint(c, region);

        return c;
    }

    /// <summary>
    /// Removes the height-0 checkpoint entry (which pins the old genesis hash) from the network
    /// region, if present. Matches the canonical <c>{ 0, uint256S("0x...")},</c> form with optional
    /// surrounding whitespace. No-op when the region has no such entry (e.g. regtest).
    /// </summary>
    private static string ClearGenesisCheckpoint(string c, string region)
    {
        (int start, int end) = LocateRegionSpan(c, region);
        string body = c[start..end];
        var rx = new Regex(
            @"\{\s*0,\s*uint256S\(""0x[0-9a-fA-F]+""\)\},?",
            RegexOptions.None, TimeSpan.FromSeconds(5));
        if (!rx.IsMatch(body))
        {
            return c;
        }

        // Replace only the first height-0 entry in the region (checkpointData precedes
        // checkpointIndexData; both begin with a height-0 entry — drop both genesis pins).
        string patched = rx.Replace(body, "/* genesis checkpoint cleared */");
        return string.Concat(c.AsSpan(0, start), patched, c.AsSpan(end));
    }

    /// <summary>Locates a region span [anchorStart, nextClassOrEof) the same way PatchSetEngine does.</summary>
    private static (int Start, int End) LocateRegionSpan(string c, string region)
    {
        int start = c.IndexOf(region, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new PatchAnchorException($"region anchor [{region}] not found");
        }

        int next = c.IndexOf("\nclass ", start + region.Length, StringComparison.Ordinal);
        return (start, next < 0 ? c.Length : next);
    }

    private static void PatchBinaryNames(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);
        m = RenameMakefilePrograms(m, "verge", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    /// <summary>
    /// Renames the autotools daemon/cli/tx triple in <c>src/Makefile.am</c> from <paramref name="oldBase"/>
    /// (<c>verge</c> → <c>verged</c>/<c>verge-cli</c>/<c>verge-tx</c>) to <paramref name="newBinaryName"/>.
    /// Both the <c>bin_PROGRAMS</c> entries and the per-program automake variable prefixes
    /// (<c>verged_*</c>, <c>verge_cli_*</c>, <c>verge_tx_*</c>) are renamed; RHS source filenames
    /// (<c>verged.cpp</c>, <c>*-res.rc</c>) are left so no files move on disk. The <c>libverge_*</c>
    /// library variables have a different prefix and are untouched. Fail-loud per rename.
    /// </summary>
    private static string RenameMakefilePrograms(string makefile, string oldBase, string newBinaryName)
    {
        string newVar = ToVarPrefix(newBinaryName);

        string m = RenameProgramEntry(makefile, oldBase + "d", newBinaryName + "d");
        m = RenameProgramEntry(m, oldBase + "-cli", newBinaryName + "-cli");
        m = RenameProgramEntry(m, oldBase + "-tx", newBinaryName + "-tx");

        m = RenameProgramVariables(m, oldBase + "d", newVar + "d");
        m = RenameProgramVariables(m, oldBase + "_cli", newVar + "_cli");
        m = RenameProgramVariables(m, oldBase + "_tx", newVar + "_tx");

        return m;
    }

    private static string RenameProgramEntry(string m, string oldProgram, string newProgram)
    {
        string pattern =
            @"(?m)^(?<lead>[ \t]*bin_PROGRAMS[ \t]*\+?=[^\r\n]*?[\s=])"
            + Regex.Escape(oldProgram)
            + @"(?<trail>[ \t]|$)";
        var rx = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(5));
        MatchCollection matches = rx.Matches(m);
        if (matches.Count != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one bin_PROGRAMS entry for [{oldProgram}] in Makefile.am, found {matches.Count}");
        }

        return rx.Replace(m, match => match.Groups["lead"].Value + newProgram + match.Groups["trail"].Value);
    }

    private static string RenameProgramVariables(string m, string oldPrefix, string newPrefix)
    {
        string pattern = @"(?m)^" + Regex.Escape(oldPrefix) + @"(?<suffix>(?:_[A-Za-z0-9]+)+)(?=\s*\+?=)";
        var rx = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(5));
        if (!rx.IsMatch(m))
        {
            throw new PatchAnchorException(
                $"expected at least one line-leading [{oldPrefix}_*] automake variable in Makefile.am");
        }

        return rx.Replace(m, match => newPrefix + match.Groups["suffix"].Value);
    }

    private static string ToVarPrefix(string name)
    {
        return string.Create(name.Length, name, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char ch = src[i];
                span[i] = char.IsLetterOrDigit(ch) ? ch : '_';
            }
        });
    }

    /// <summary>
    /// Ensures an angle-bracket include is present, inserting it right after the
    /// <c>#include &lt;chainparams.h&gt;</c> line. No-op when already present.
    /// </summary>
    private static string EnsureInclude(string c, string header)
    {
        string directive = $"#include {header}";
        if (c.Contains(directive, StringComparison.Ordinal))
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include <chainparams.h>",
            "#include <chainparams.h>\n" + directive);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "scrypt",
            ["note"] = "Genesis is mined by the daemon on first start (Scrypt PoW self-mining loop). "
                + "Verge's GetHash() returns the Scrypt PoW hash, so hashGenesisBlock is the Scrypt hash. "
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
                ["algorithm"] = "scrypt",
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
        sb.Append("Generated by CoinCreators from Verge ").Append(spec.BaseVersion)
            .Append(" — multi-algo proof-of-work (scrypt/x17/lyra2rev2/groestl/blake), genesis algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on first start**. Verge's `GetHash()` returns the Scrypt");
        sb.AppendLine("PoW hash (not a separate SHA-256d header hash), so `consensus.hashGenesisBlock` IS the Scrypt");
        sb.AppendLine("hash; the nonce is ground against `GetPoWHash(ALGO_SCRYPT)`. On first start each network");
        sb.AppendLine("prints a `GENESISMINE` line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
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
            sb.Append("- bech32 hrp: ").Append(net.Bech32Hrp).AppendLine();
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
