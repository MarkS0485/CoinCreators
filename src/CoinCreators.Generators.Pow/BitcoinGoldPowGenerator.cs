using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Bitcoin Gold (BTG v0.17.3) clone. BTG is Bitcoin Core 0.17 lineage (autotools) whose
/// chain parameters live in <c>src/chainparams.cpp</c> and whose binaries are named in
/// <c>src/Makefile.am</c>. Its production PoW is <b>Equihash-BTG (144,5)</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The equihash "genesis solver" turns out not to be needed for this base — and that is a real,
/// verified property of BTG, not a shortcut.</b> BTG kept Bitcoin's original legacy genesis block.
/// Equihash only activates at <c>BTGEquihashForkHeight</c> (2001 on regtest); the genesis is at
/// <c>nHeight=0</c>, far below the legacy/equihash boundaries. Two facts make the genesis a plain
/// SHA-256d block with no Equihash solution:
/// </para>
/// <list type="number">
/// <item><description>
/// <c>CBlockHeader::GetHash(consensus)</c> (primitives/block.cpp) serialises with
/// <c>SERIALIZE_BLOCK_LEGACY</c> whenever <c>nHeight &lt; params.BTGHeight</c> — for the genesis that
/// drops <c>nHeight</c>/<c>nReserved</c>/<c>nSolution</c> entirely, so the genesis hash is exactly the
/// classic Bitcoin SHA-256d header hash (that is why the unmodified base still asserts Bitcoin's own
/// <c>0f9188…</c>/<c>000000000019d6…</c> genesis hashes).
/// </description></item>
/// <item><description>
/// Every startup PoW path treats the genesis as pre-fork: <c>postfork = nHeight &gt;= BTGHeight</c> is
/// <c>false</c> at height 0, so <c>CheckEquihashSolution</c> is never called for it; only
/// <c>CheckProofOfWork(block.GetHash(), nBits, /*postfork=*/false, …)</c> (a SHA-256d target compare)
/// runs (validation.cpp ReadBlockFromDisk / CheckBlockHeader). Moreover <c>AcceptBlockHeader</c>
/// short-circuits the genesis by hash before any header check.
/// </description></item>
/// </list>
/// <para>
/// So the genesis is mined exactly like a SHA-256d coin. Rather than re-implement BTG's bespoke legacy
/// serialisation (uint256 <c>nNonce</c>, conditional <c>nHeight</c>/<c>nReserved</c>) in managed C#, the
/// generator uses the <b>daemon-mined</b> approach (as the Litecoin generator does for Scrypt): each
/// per-network <c>assert(consensus.hashGenesisBlock == uint256S("0x…"))</c> in
/// <c>chainparams.cpp</c> is rewritten into a loop that grinds <c>genesis.nNonce</c> until
/// <c>UintToArith256(genesis.GetHash(consensus)) &lt;= target</c> — i.e. against the very
/// <c>GetHash(consensus)</c> the daemon itself checks, so the serialisation is correct by construction.
/// It then pins <c>consensus.hashGenesisBlock = genesis.GetHash(consensus)</c> and prints a
/// <c>GENESISMINE</c> line. On regtest (<c>nBits=0x207fffff</c>, max target) the very first nonce passes
/// instantly. <c>nNonce</c> is a uint256, so the loop increments it via
/// <c>ArithToUint256(UintToArith256(nNonce) + 1)</c>.
/// </para>
/// <para>
/// <b>CreateGenesisBlock signature.</b> BTG's helper is
/// <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, genesisReward)</c> — nBits is the THIRD
/// argument. Binaries are <c>bgoldd</c>/<c>bgold-cli</c>/<c>bitcoin-tx</c> in Makefile.am; they are
/// rebranded to the coin (<c>moongoldd</c>/<c>moongold-cli</c>/<c>moongold-tx</c>).
/// </para>
/// </remarks>
public sealed class BitcoinGoldPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";
    private const string UtilRel = "src/util.cpp";

    // Shared genesis-helper literals (one global edit each). BTG's pszTimestamp is the original
    // Bitcoin one; the genesis output pubkey is a bare hex literal passed to ParseHex(...).
    private const string OrigPszTimestamp =
        "\"The Times 03/Jan/2009 Chancellor on brink of second bailout for banks\"";
    private const string OrigGenesisOutputHex =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    // Daemon genesis mining loop (SHA-256d, BTG legacy genesis). Grinds the uint256 nNonce until
    // GetHash(consensus) meets the target, pins hashGenesisBlock, prints once. A process-static cache
    // keyed by (nBits,nTime) memoises the mined nonce so BTG's repeated CMainParams constructions
    // (SetupServerArgs + SelectParams) re-use the first mine instead of re-grinding/re-printing.
    // References only `genesis`/`consensus`, present in every chainparams network scope. The comparison
    // is on UintToArith256(genesis.GetHash(consensus)) — exactly what CheckProofOfWork(block.GetHash(),
    // nBits, postfork=false, …) uses for the (pre-fork) genesis — so the mined block passes the daemon's
    // own startup PoW check.
    private const string MiningLoop =
        "{ static std::map<std::pair<uint32_t,uint32_t>,std::pair<uint256,uint256>> ccCache; "
        + "auto ccKey = std::make_pair(genesis.nBits, genesis.nTime); auto ccIt = ccCache.find(ccKey); "
        + "if (ccIt != ccCache.end()) { genesis.nNonce = ccIt->second.first; consensus.hashGenesisBlock = ccIt->second.second; } "
        + "else { arith_uint256 bnTarget; bool fNeg, fOver; bnTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetHash(consensus)) > bnTarget) { "
        + "genesis.nNonce = ArithToUint256(UintToArith256(genesis.nNonce) + 1); } "
        + "consensus.hashGenesisBlock = genesis.GetHash(consensus); "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%s time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce.GetHex().c_str(), genesis.nTime, "
        + "genesis.GetHash(consensus).ToString().c_str(), genesis.hashMerkleRoot.ToString().c_str()); "
        + "ccCache[ccKey] = std::make_pair(genesis.nNonce, consensus.hashGenesisBlock); } }";

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.BitcoinGold;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.BitcoinGold
            && string.Equals(spec.Algorithm, "equihash", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + SHA-256d genesis self-mining injected (BTG legacy genesis)"));

            PatchBinaryNames(spec, context.OutputPath, files);
            PatchBranding(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (daemon-mined, SHA-256d legacy genesis)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box (legacy SHA-256d): no constants to return.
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

        // 2. Per-network identity. BTG's CreateGenesisBlock signature is (nTime, nNonce, nBits, nVersion,
        //    reward). Magic bytes are set field-by-field; main sets all four, but testnet/regtest only
        //    OVERRIDE indices 0..3 individually (testnet inherits index 0 from elsewhere), so each index
        //    is patched independently and tolerated-if-absent.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0xe1, 0x47, 0x6d, 0x44],
            origPort: 8338,
            origBech32Hrp: "btg");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xe2, 0x48, 0x6e, 0x45],
            origPort: 18338,
            origBech32Hrp: "tbtg");

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda],
            origPort: 18444,
            origBech32Hrp: "btgrt");

        // 3. Ensure the headers the mining loop needs. BTG's chainparams.cpp already includes
        //    <arith_uint256.h>; <cstdio>/<map>/<utility> are ensured for fprintf and the static cache.
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        // 4. Genesis: rewrite each hashGenesisBlock assert into the SHA-256d mining loop, and drop the
        //    merkle asserts (the daemon-mined block carries the genuine merkle root). One loop per
        //    network. On regtest the very first nonce is already a valid PoW.
        c = InjectMiningLoops(c);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Rewrites every <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> into the BTG
    /// SHA-256d mining loop and removes the <c>hashMerkleRoot</c> asserts. One loop per network.
    /// </summary>
    private static string InjectMiningLoops(string c)
    {
        var hashAssert = new Regex(
            @"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));
        var merkleAssert = new Regex(
            @"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));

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
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origBech32Hrp)
    {
        // Genesis call: reset nNonce to 0 (the loop grinds it), apply recipe nTime/nBits/reward.
        // BTG signature: CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward).
        c = RewriteGenesisCall(c, region, net, reward);

        // Magic bytes — each index patched independently (tolerated if a network doesn't set it here).
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = ReplaceInRegionIfPresent(c, region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]:x2};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        // P2P port.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // base58 prefixes (BTG aligns the '=' on SECRET_KEY; the regex tolerates the spacing).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // bech32 HRP.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"bech32_hrp = \"{origBech32Hrp}\";",
            $"bech32_hrp = \"{net.Bech32Hrp}\";");

        // Drop compiled-in fixed seeds where present (Bitcoin/BTG IPs). main/testnet use the
        // pnSeed6_* form; when the recipe configures seedNodes, also clear DNS vSeeds and add them.
        c = DropFixedSeeds(c, region, net);

        return c;
    }

    /// <summary>
    /// Rewrites the per-network <c>genesis = CreateGenesisBlock(nTime, nNonce, nBits, 1, 50 * COIN);</c>
    /// call with the recipe's nTime/nBits/reward and nNonce reset to 0 (the injected loop grinds it).
    /// BTG's nNonce literal is hex (e.g. <c>0x56bd5142</c>) on testnet and decimal on main/regtest, so
    /// the pattern accepts either.
    /// </summary>
    private static string RewriteGenesisCall(string c, string region, NetworkSpec net, long reward)
    {
        return PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"genesis = CreateGenesisBlock\(\d+,\s*(?:0x[0-9a-fA-F]+|\d+),\s*0x[0-9a-fA-F]+,\s*1,\s*50 \* COIN\);",
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");
    }

    /// <summary>
    /// Drops the base chain's compiled-in fixed seeds for a network. main/testnet build
    /// <c>vFixedSeeds = std::vector&lt;SeedSpec6&gt;(pnSeed6_X, pnSeed6_X + ARRAYLEN(pnSeed6_X));</c>;
    /// regtest already clears them. When the recipe supplies seedNodes, clears DNS vSeeds and wires the
    /// configured ones in (BTG resolves each vSeeds entry, so a literal IP works as a seed).
    /// </summary>
    private static string DropFixedSeeds(string c, string region, NetworkSpec net)
    {
        var rx = new Regex(
            @"vFixedSeeds = std::vector<SeedSpec6>\(pnSeed6_\w+, pnSeed6_\w+ \+ ARRAYLEN\(pnSeed6_\w+\)\);",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));

        (int start, int end) = LocateRegion(c, region);
        string body = c[start..end];
        if (!rx.IsMatch(body))
        {
            return c; // regtest (no fixed seeds) — nothing to drop.
        }

        string replacement = "vFixedSeeds.clear();";
        if (net.Seeds.Count > 0)
        {
            var sb = new StringBuilder("vFixedSeeds.clear();\n        vSeeds.clear();");
            foreach (string seed in net.Seeds)
            {
                sb.Append("\n        vSeeds.emplace_back(\"").Append(seed).Append("\", true);");
            }

            replacement = sb.ToString();
        }

        body = rx.Replace(body, replacement, 1);
        return string.Concat(c.AsSpan(0, start), body, c.AsSpan(end));
    }

    /// <summary>
    /// Renames the autotools program triple in <c>src/Makefile.am</c>. BTG's binaries are
    /// <c>bgoldd</c>/<c>bgold-cli</c> (variable prefix <c>bgold_cli</c>) and <c>bitcoin-tx</c>
    /// (variable prefix <c>bitcoin_tx</c>). All three are rebranded to the coin's binary name. RHS
    /// source filenames (<c>bitcoind.cpp</c>, <c>*-res.rc</c>) are left untouched so no files move.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string newVar = ToVarPrefix(b.BinaryName);
        string path = Path.Combine(outRoot, MakefileRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);

        // bin_PROGRAMS entries (hyphenated form).
        m = RenameProgramEntry(m, "bgoldd", b.BinaryName + "d");
        m = RenameProgramEntry(m, "bgold-cli", b.BinaryName + "-cli");
        m = RenameProgramEntry(m, "bitcoin-tx", b.BinaryName + "-tx");

        // Per-program automake variables (prefix form, any uppercase suffix).
        m = RenameProgramVariables(m, "bgoldd", newVar + "d");
        m = RenameProgramVariables(m, "bgold_cli", newVar + "_cli");
        m = RenameProgramVariables(m, "bitcoin_tx", newVar + "_tx");

        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    /// <summary>
    /// Rebrands the conf filename and Unix/Windows/macOS data-dir names in <c>src/util.cpp</c>. Each
    /// edit is tolerated-if-absent so the generator never fails the build over cosmetic branding.
    /// </summary>
    private static void PatchBranding(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, UtilRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string u = File.ReadAllText(path);
        bool any = false;
        any |= TryReplaceGlobalOnce(ref u,
            "const char * const BITCOIN_CONF_FILENAME = \"bitcoingold.conf\";",
            $"const char * const BITCOIN_CONF_FILENAME = \"{b.ConfFileName}\";");
        any |= TryReplaceGlobalOnce(ref u,
            "return GetSpecialFolderPath(CSIDL_APPDATA) / \"BitcoinGold\";",
            $"return GetSpecialFolderPath(CSIDL_APPDATA) / \"{b.DataDirOther}\";");
        any |= TryReplaceGlobalOnce(ref u,
            "return pathRet / \"Library/Application Support/BitcoinGold\";",
            $"return pathRet / \"Library/Application Support/{b.DataDirOther}\";");
        any |= TryReplaceGlobalOnce(ref u,
            "return pathRet / \".bitcoingold\";",
            $"return pathRet / \".{b.BinaryName}\";");

        if (any)
        {
            File.WriteAllText(path, u);
            files.Add(new GeneratedFile(UtilRel, "conf filename + data dir names branded"));
        }
    }

    // ---- helpers ----

    private static bool TryReplaceGlobalOnce(ref string content, string target, string replacement)
    {
        if (CountOccurrences(content, target) != 1)
        {
            return false;
        }

        content = content.Replace(target, replacement, StringComparison.Ordinal);
        return true;
    }

    /// <summary>Replaces a literal in a region only if it occurs exactly once there; otherwise no-op.</summary>
    private static string ReplaceInRegionIfPresent(string content, string region, string target, string replacement)
    {
        (int start, int end) = LocateRegion(content, region);
        string body = content[start..end];
        if (CountOccurrences(body, target) != 1)
        {
            return content;
        }

        body = body.Replace(target, replacement, StringComparison.Ordinal);
        return string.Concat(content.AsSpan(0, start), body, content.AsSpan(end));
    }

    private static (int Start, int End) LocateRegion(string content, string regionAnchor)
    {
        int start = content.IndexOf(regionAnchor, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new PatchAnchorException($"region anchor [{regionAnchor}] not found");
        }

        int searchFrom = start + regionAnchor.Length;
        int next = content.IndexOf("\nclass ", searchFrom, StringComparison.Ordinal);
        int end = next < 0 ? content.Length : next;
        return (start, end);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        if (needle.Length == 0)
        {
            return 0;
        }

        int count = 0;
        int i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
        {
            count++;
            i += needle.Length;
        }

        return count;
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
    /// Ensures an angle-bracket include is present, inserting it right after
    /// <c>#include &lt;chainparams.h&gt;</c> (which BTG's chainparams.cpp always has). No-op when present.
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
            ["algorithm"] = "equihash",
            ["note"] = "BTG keeps Bitcoin's LEGACY genesis: nHeight=0 < BTGHeight, so the genesis is a "
                + "plain SHA-256d block with no Equihash solution (postfork=false at startup). The daemon "
                + "mines its own genesis on first start (SHA-256d self-mining loop over GetHash(consensus)). "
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
                ["algorithm"] = "sha256d (legacy genesis)",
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
        sb.Append("Generated by CoinCreators from Bitcoin Gold ").Append(spec.BaseVersion)
            .Append(" — Equihash-BTG proof-of-work, algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("**Genesis.** BTG kept Bitcoin's legacy genesis block. The genesis is at height 0, below");
        sb.AppendLine("`BTGHeight`/`BTGEquihashForkHeight`, so `GetHash(consensus)` serialises it in legacy form");
        sb.AppendLine("(no nHeight/nReserved/nSolution) and every startup PoW check runs with `postfork=false` —");
        sb.AppendLine("i.e. the genesis is a plain SHA-256d block with **no Equihash solution required**. The");
        sb.AppendLine("daemon mines its own genesis on first start (SHA-256d loop over `GetHash(consensus)`); each");
        sb.AppendLine("network prints a `GENESISMINE` line on stderr — pin those hashes.");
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
