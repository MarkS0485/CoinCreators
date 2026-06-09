using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Pepecoin (v1.0.1) clone. Pepecoin is a Dogecoin Core / Luckycoin lineage autotools
/// project whose chain parameters live in <c>src/chainparams.cpp</c> and whose binaries
/// (<c>pepecoind</c>/<c>pepecoin-cli</c>/<c>pepecoin-tx</c>) are named in <c>src/Makefile.am</c>.
/// The PoW is <b>Scrypt</b> with <b>AuxPoW</b> (merged mining, ChainID 63 = 0x003f). Scrypt cannot be
/// mined in managed C#, so the genesis is <b>compile-and-mine</b>: each network's genesis assert is
/// rewritten into a loop that grinds the nonce until the block's own Scrypt PoW hash meets the target,
/// prints the result, and pins <c>consensus.hashGenesisBlock</c> — i.e. the daemon mines its own genesis
/// on first start.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the Scrypt grind (not the shared GenesisH0 helper)?</b> Same reason as Litecoin: Pepecoin's
/// block header hash is SHA-256d (<c>GetHash()</c>, what <c>hashGenesisBlock</c> stores) but its
/// proof-of-work check uses a <i>separate</i> Scrypt hash — <c>CheckProofOfWork(block.GetPoWHash(), …)</c>
/// where <c>CPureBlockHeader::GetPoWHash()</c> = <c>scrypt_1024_1_1_256</c>. So the nonce must be ground
/// until the <i>Scrypt</i> hash meets the target, or the daemon rejects its own genesis. The injected
/// loop grinds <c>UintToArith256(genesis.GetPoWHash()) &lt;= bnTarget</c> (exactly what
/// <c>CheckProofOfWork</c> tests), then pins <c>consensus.hashGenesisBlock = genesis.GetHash()</c>.
/// </para>
/// <para>
/// <b>Dogecoin multi-era consensus.</b> Pepecoin keeps several era copies of the consensus params
/// (<c>consensus</c>, <c>digishieldConsensus</c>, <c>minDifficultyConsensus</c> on testnet,
/// <c>auxpowConsensus</c>) and mirrors <c>hashGenesisBlock</c> into each one right before the assert,
/// each as <c>&lt;era&gt;.hashGenesisBlock = consensus.hashGenesisBlock;</c>. The mining loop replaces only
/// the line <c>consensus.hashGenesisBlock = genesis.GetHash();</c>; the era mirror lines that follow read
/// <c>consensus.hashGenesisBlock</c> and therefore stay correct after the grind. The two
/// <c>assert(... == uint256S("0x…"))</c> lines (genesis hash + merkle root) are removed.
/// </para>
/// <para>
/// <b>Checkpoints reference the old genesis hash.</b> Each network's <c>checkpointData</c> pins
/// height 0 to the upstream genesis hash. Because the mined genesis hash differs, the height-0
/// checkpoint entry is removed (an unreached checkpoint such as main's height-40477 is harmless and is
/// left in place).
/// </para>
/// <para>
/// <b>Includes.</b> Pepecoin uses quoted includes (<c>#include "chainparams.h"</c>) and pulls in neither
/// <c>&lt;arith_uint256.h&gt;</c> nor <c>&lt;cstdio&gt;</c>/<c>&lt;map&gt;</c>/<c>&lt;utility&gt;</c>, all of
/// which the loop needs, so they are ensured (quoted form) after the <c>"chainparams.h"</c> include.
/// </para>
/// <para>
/// <b>CreateGenesisBlock.</b> Pepecoin's per-network helper is
/// <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, genesisReward)</c> (the <c>pszTimestamp</c> and
/// genesis output script are baked into a shared overload, so they are patched once globally). The base
/// genesis reward is <c>88 * COIN</c>. AuxPoW and the genesis output reward inherit unchanged.
/// </para>
/// </remarks>
public sealed class PepecoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // Shared genesis-helper literals (one global edit each). The pszTimestamp and the genesis output
    // pubkey are baked into Pepecoin's single-arg CreateGenesisBlock overload, shared by all networks.
    private const string OrigPszTimestamp =
        "\"WSJ 1/22/24 - Fed Review Clears Central Bank Officials of Violating Rules\"";

    // The genesis output pubkey is a raw hex literal passed to ParseHex(...) (no surrounding quotes
    // here — ReplaceGlobalOnce matches the bare hex, which is unique in the file).
    private const string OrigGenesisOutputHex =
        "0436d04f40a76a1094ea10b14a513b62bfd0b47472dda1c25aa9cf8266e53f3c4353680146177f8a3b328ed2c6e02f2b8e051d9d5ffc61a4e6ccabd03409109a5a";

    // Pepecoin/Scrypt genesis mining loop: grind nNonce until the SCRYPT PoW hash meets the target,
    // print once, then pin the SHA-256d header hash as consensus.hashGenesisBlock. References only
    // `genesis`/`consensus`, which exist in every chainparams network scope; the era-copy mirror lines
    // that follow this statement re-read consensus.hashGenesisBlock and stay correct.
    //
    // A function-local static cache keyed by (nBits,nTime) memoises the mined nonce so a network whose
    // params object is constructed more than once per process is not re-ground (and not re-printed). The
    // comparison is on UintToArith256(GetPoWHash()) — exactly what CheckProofOfWork uses — so the mined
    // block passes the daemon's own PoW check at runtime.
    private const string MiningLoop =
        "{ static std::map<std::pair<uint32_t,uint32_t>,std::pair<uint32_t,uint256>> ccCache; "
        + "auto ccKey = std::make_pair(genesis.nBits, genesis.nTime); auto ccIt = ccCache.find(ccKey); "
        + "if (ccIt != ccCache.end()) { genesis.nNonce = ccIt->second.first; consensus.hashGenesisBlock = ccIt->second.second; } "
        + "else { arith_uint256 bnTarget; bool fNeg, fOver; bnTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetPoWHash()) > bnTarget) { ++genesis.nNonce; } "
        + "consensus.hashGenesisBlock = genesis.GetHash(); "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u powhash=%s hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetPoWHash().ToString().c_str(), "
        + "genesis.GetHash().ToString().c_str(), genesis.hashMerkleRoot.ToString().c_str()); "
        + "ccCache[ccKey] = std::make_pair(genesis.nNonce, consensus.hashGenesisBlock); } }";

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Pepecoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Pepecoin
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + Scrypt/AuxPoW genesis self-mining injected"));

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

        // 1. Shared genesis-helper literals (global, exactly once each).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisOutputHex, spec.Identity.GenesisPubKeyHex);

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network identity. Pepecoin's CreateGenesisBlock signature is
        //    (nTime, nNonce, nBits, nVersion, reward); base reward literal is `88 * COIN`. No bech32.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward, spec,
            origMagic: [0xc0, 0xa0, 0xf0, 0xe0],
            origPort: 33874);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward, spec,
            origMagic: [0xfe, 0xc1, 0xdb, 0xcc],
            origPort: 44874);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward, spec,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda],
            origPort: 18444);

        // 3. Ensure the headers the mining loop needs. arith_uint256.h is a local project header
        //    (quoted include, as the rest of the tree uses); cstdio/map/utility are standard library
        //    headers (angle-bracket includes). Pepecoin's chainparams.cpp pulls in none of these.
        c = EnsureInclude(c, "\"arith_uint256.h\"");
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        // 4. Genesis: rewrite each `consensus.hashGenesisBlock = genesis.GetHash();` into the Scrypt
        //    mining loop and drop the genesis-hash + merkle asserts. The era-copy mirror lines that
        //    follow re-read consensus.hashGenesisBlock and remain correct.
        c = InjectScryptMiningLoops(c);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Rewrites every <c>consensus.hashGenesisBlock = genesis.GetHash();</c> (one per network) into the
    /// Pepecoin Scrypt mining loop, and removes the genesis-hash and <c>hashMerkleRoot</c> asserts (the
    /// daemon-mined block carries the genuine merkle root and a freshly mined genesis hash).
    /// </summary>
    private static string InjectScryptMiningLoops(string c)
    {
        const string PinLine = "consensus.hashGenesisBlock = genesis.GetHash();";

        var hashAssert = new Regex(
            @"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));
        var merkleAssert = new Regex(
            @"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));

        int pinCount = CountOccurrences(c, PinLine);
        if (pinCount == 0)
        {
            throw new InvalidOperationException(
                "no `consensus.hashGenesisBlock = genesis.GetHash();` found — wrong base or already patched.");
        }

        c = c.Replace(PinLine, MiningLoop, StringComparison.Ordinal);

        int assertCount = hashAssert.Count(c);
        if (assertCount == 0)
        {
            throw new InvalidOperationException(
                "no `assert(consensus.hashGenesisBlock == uint256S(\"0x...\"))` found — wrong base or already patched.");
        }

        c = hashAssert.Replace(c, _ => "/* genesis-hash assert removed for mining */");
        c = merkleAssert.Replace(c, _ => "/* merkle assert removed for mining */");
        return c;
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward, CoinSpec spec,
        byte[] origMagic, int origPort)
    {
        // Genesis call: reset nNonce to 0 (the loop grinds it), apply recipe nTime/nBits/reward.
        // Pepecoin signature: CreateGenesisBlock(nTime, nNonce, nBits, nVersion, 88 * COIN).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"genesis = CreateGenesisBlock\(\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*1,\s*88 \* COIN\);",
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");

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

        // base58 prefixes. Pepecoin (Dogecoin lineage) writes `std::vector<unsigned char>(1,N)`
        // followed by an optional inline comment; the regex tolerates surrounding whitespace.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // The per-network `checkpointData` height-0 entry pins the upstream (pre-mine) genesis hash and
        // is deliberately left untouched: in the Dogecoin lineage the height-0 checkpoint does not
        // hard-reject a freshly mined genesis (proven by the sibling Dogecoin build, which leaves it in
        // place and still accepts genesis at height 0). Removing it would empty `map_list_of` on the
        // networks whose only checkpoint is height 0 (testnet/regtest), which fails to compile with an
        // unresolved-overload error.
        return c;
    }

    /// <summary>
    /// Renames the output binaries from <c>pepecoind</c>/<c>pepecoin-cli</c>/<c>pepecoin-tx</c> to the
    /// coin's branding in <c>src/Makefile.am</c>.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);
        m = RenameMakefilePrograms(m, "pepecoin", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    /// <summary>
    /// Renames the autotools daemon/cli/tx triple in <c>src/Makefile.am</c> from
    /// <paramref name="oldBase"/> (e.g. <c>pepecoin</c>) to <paramref name="newBinaryName"/>. In automake
    /// a program's name appears in <c>bin_PROGRAMS</c> AND as the prefix of its per-program variables
    /// (<c>pepecoind_SOURCES</c>, <c>pepecoin_cli_LDADD</c>, … with '-' → '_'), so both are renamed; RHS
    /// source filenames (<c>bitcoind.cpp</c>, <c>*-res.rc</c>) are left untouched so no files move on
    /// disk. Fail-loud: each rename must match where expected.
    /// </summary>
    private static string RenameMakefilePrograms(string makefile, string oldBase, string newBinaryName)
    {
        string newVar = ToVarPrefix(newBinaryName);

        // bin_PROGRAMS += <program>  (hyphenated form; whole-token match).
        string m = RenameProgramEntry(makefile, oldBase + "d", newBinaryName + "d");
        m = RenameProgramEntry(m, oldBase + "-cli", newBinaryName + "-cli");
        m = RenameProgramEntry(m, oldBase + "-tx", newBinaryName + "-tx");

        // Per-program automake variables (prefix form). Rename by prefix, any uppercase suffix.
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

    /// <summary>The automake variable-name form of a program name: non-alphanumerics become <c>_</c>.</summary>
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
    /// Ensures an include is present, inserting it right after the <c>#include "chainparams.h"</c> line
    /// (which Pepecoin's chainparams.cpp always has). <paramref name="includeToken"/> is the full token
    /// after <c>#include </c> — either quoted (<c>"arith_uint256.h"</c>) for a local project header or
    /// angle-bracketed (<c>&lt;cstdio&gt;</c>) for a standard header. No-op when already present in
    /// either quoted or angle-bracket form (so we never duplicate an include the base already has).
    /// </summary>
    private static string EnsureInclude(string c, string includeToken)
    {
        // The bare header name, used to detect an existing include in either bracketing style.
        string bare = includeToken.Trim('"', '<', '>');
        string quoted = $"#include \"{bare}\"";
        string angled = $"#include <{bare}>";
        if (c.Contains(quoted, StringComparison.Ordinal) || c.Contains(angled, StringComparison.Ordinal))
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include \"chainparams.h\"",
            "#include \"chainparams.h\"\n#include " + includeToken);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
        {
            count++;
            i += needle.Length;
        }

        return count;
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "scrypt",
            ["auxpow"] = true,
            ["note"] = "Genesis is mined by the daemon on first start (Scrypt PoW self-mining loop). "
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
        sb.Append("Generated by CoinCreators from Pepecoin ").Append(spec.BaseVersion)
            .Append(" — Scrypt proof-of-work + AuxPoW (ChainID 63), algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on first start**. Pepecoin's PoW check uses a Scrypt");
        sb.AppendLine("hash (`GetPoWHash()`) distinct from the SHA-256d header hash (`GetHash()`), so the nonce");
        sb.AppendLine("is ground against the Scrypt hash; `consensus.hashGenesisBlock` is then the SHA-256d hash,");
        sb.AppendLine("mirrored into the digishield/auxpow consensus eras. On first start each network prints a");
        sb.AppendLine("`GENESISMINE` line on stderr — pin those hashes.");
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
