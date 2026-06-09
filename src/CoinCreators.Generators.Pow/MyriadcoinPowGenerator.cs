using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Myriadcoin (v0.14.2 branding; Bitcoin-Core ~0.17 lineage) clone. Myriadcoin is the
/// ORIGINAL multi-algo chain — five simultaneous PoW algorithms (sha256d/scrypt/myr-groestl/skein/
/// qubit, with yescrypt/argon2d reserved) selected per block by bits of <c>nVersion</c>. It is an
/// autotools project whose chain parameters live in <c>src/chainparams.cpp</c> and whose binaries
/// (<c>myriadcoind</c>/<c>myriadcoin-cli</c>/<c>myriadcoin-tx</c>) are named in <c>src/Makefile.am</c>.
/// The <b>genesis is mined with SHA-256d</b>, which uniquely makes the multi-algo PoW hash identical to
/// the header hash, so the genesis is <b>compile-and-mine</b>: each genesis-hash assert in
/// <c>chainparams.cpp</c> is rewritten into a loop that grinds the nonce until the block's own PoW hash
/// meets the target, prints the result, and pins <c>consensus.hashGenesisBlock</c> — i.e. the daemon
/// mines its own genesis on first start.
/// </summary>
/// <remarks>
/// <para>
/// <b>How the multi-algo nVersion selects SHA-256d.</b> Myriadcoin encodes the algorithm in three bits
/// of <c>nVersion</c>: <c>BLOCK_VERSION_ALGO = (7 &lt;&lt; 9)</c> (<c>src/primitives/pureheader.h</c>).
/// <c>GetAlgo(nVersion)</c> switches on <c>nVersion &amp; BLOCK_VERSION_ALGO</c>; the value <c>0</c> maps
/// to <c>ALGO_SHA256D</c>. The base genesis uses <c>nVersion = 2</c> (<c>2 &amp; (7&lt;&lt;9) == 0</c>),
/// so the genesis algorithm is SHA-256d — the default/lowest. This generator preserves that
/// <c>nVersion</c> (it is captured and re-emitted unchanged), so the genesis stays on the sha256d path.
/// </para>
/// <para>
/// <b>Which hash is ground.</b> The daemon's startup PoW check is, for a non-auxpow block,
/// <c>CheckProofOfWork(block.GetPoWHash(algo, params), algo, block.nBits, params)</c> in
/// <c>CheckProofOfWork(const CBlockHeader&amp;, …)</c> (<c>src/validation.cpp</c>), where
/// <c>algo = block.GetAlgo()</c>. For <c>ALGO_SHA256D</c>, <c>CPureBlockHeader::GetPoWHash</c>
/// (<c>src/primitives/pureheader.cpp</c>) <i>returns <c>GetHash()</c></i> — the plain SHA-256d header
/// hash. So for the genesis the PoW hash and the identity hash coincide, and the mining loop grinds
/// <c>genesis.GetPoWHash(genesis.GetAlgo(), consensus)</c> (== <c>GetHash()</c>) until it meets the
/// target, then pins <c>consensus.hashGenesisBlock = genesis.GetHash()</c> (what the assert and the rest
/// of the code expect). The multi-algo per-algo difficulty is left untouched.
/// </para>
/// <para>
/// <b>powLimit per network.</b> <c>CheckProofOfWork</c> (<c>src/pow.cpp</c>) rejects a target above
/// <c>powLimit</c>, so each network's <c>consensus.powLimit</c> is repointed to the recipe's nBits
/// target. Myriadcoin writes main/testnet powLimit as <c>ArithToUint256(~arith_uint256(0) &gt;&gt; N)</c>
/// and regtest as <c>uint256S("7fff…ffff")</c> (no <c>0x</c> prefix); both forms are rewritten to
/// <c>uint256S("&lt;target&gt;")</c>. On the regtest <c>0x207fffff</c> target the very first nonce is
/// typically already a valid PoW, so the daemon's self-mine is instant.
/// </para>
/// <para>
/// <b>CreateGenesisBlock signature.</b> <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward)</c>
/// — nBits is the THIRD argument, nVersion the FOURTH; the base reward literal is <c>1000 * COIN</c>.
/// Each per-network call is rewritten with the recipe's nTime/nBits/reward, nNonce reset to 0 (the loop
/// grinds it) and nVersion preserved (it selects sha256d). The merkle asserts are dropped (the
/// daemon-mined block carries the genuine merkle root). The genesis output pubkey hex and the shared
/// <c>pszTimestamp</c> are repointed globally. <c>arith_uint256.h</c> is already included by Myriadcoin's
/// chainparams.cpp; only <c>&lt;cstdio&gt;</c>/<c>&lt;map&gt;</c>/<c>&lt;utility&gt;</c> are ensured for
/// the loop's <c>fprintf</c> + cache.
/// </para>
/// </remarks>
public sealed class MyriadcoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // Shared genesis-helper literals (one global edit each).
    private const string OrigPszTimestamp = "\"2014-02-23 FT - G20 aims to add $2tn to global economy\"";

    // The genesis output pubkey is a raw hex literal passed to ParseHex(...) (no surrounding quotes
    // here — ReplaceGlobalOnce matches the bare hex, which is unique in the file).
    private const string OrigGenesisOutputHex =
        "04e941763c7750969e751bee1ffbe96a651a0feb131db046546c219ea40bff40b95077dc9ba1c05af991588772d8daabbda57386c068fb9bc7477c5e28702d5eb9";

    // Myriadcoin-specific genesis mining loop: grind nNonce until the multi-algo PoW hash (SHA-256d for
    // the genesis's nVersion=2) meets the target, print the result once, then pin the SHA-256d header
    // hash as hashGenesisBlock. For ALGO_SHA256D, GetPoWHash(algo, params) == GetHash(), so this grinds
    // exactly the hash CheckProofOfWork validates at startup. References only `genesis`/`consensus`,
    // which exist in every chainparams network scope. A function-local static cache keyed by
    // (nBits,nTime) memoises the mined nonce: the daemon constructs each params object several times per
    // process (SetupServerArgs + SelectParams), and this re-uses the first mine instead of re-grinding
    // (and re-printing) each time.
    private const string MiningLoop =
        "{ static std::map<std::pair<uint32_t,uint32_t>,std::pair<uint32_t,uint256>> ccCache; "
        + "auto ccKey = std::make_pair(genesis.nBits, genesis.nTime); auto ccIt = ccCache.find(ccKey); "
        + "if (ccIt != ccCache.end()) { genesis.nNonce = ccIt->second.first; consensus.hashGenesisBlock = ccIt->second.second; } "
        + "else { arith_uint256 bnTarget; bool fNeg, fOver; bnTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetPoWHash(genesis.GetAlgo(), consensus)) > bnTarget) { ++genesis.nNonce; } "
        + "consensus.hashGenesisBlock = genesis.GetHash(); "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u algo=%d powhash=%s hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetAlgo(), "
        + "genesis.GetPoWHash(genesis.GetAlgo(), consensus).ToString().c_str(), "
        + "genesis.GetHash().ToString().c_str(), genesis.hashMerkleRoot.ToString().c_str()); "
        + "ccCache[ccKey] = std::make_pair(genesis.nNonce, consensus.hashGenesisBlock); } }";

    // Myriadcoin uses the canonical uint256S("0x...") assert form. Every hashGenesisBlock assert becomes
    // the mining loop; every merkle assert is dropped (the daemon-mined block carries the genuine merkle
    // root).
    private static readonly Regex GenesisHashAssertRx = new(
        @"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex MerkleAssertRx = new(
        @"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Myriadcoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Myriadcoin
            && string.Equals(spec.Algorithm, "sha256d", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; multi-algo SHA-256d genesis self-mining injected (compile-and-mine)"));

            PatchBinaryNames(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (sha256d, daemon-mined)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box (SHA-256d), not in C#: no managed constants.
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

        // 2. Per-network identity. Myriadcoin main/testnet write powLimit as
        //    ArithToUint256(~arith_uint256(0) >> N); regtest as uint256S("...") (no 0x prefix).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0xaf, 0x45, 0x76, 0xee],
            origPort: 10888,
            origBech32: "my",
            origFixedSeedsSymbol: "pnSeed6_main",
            origPowLimitIsArith: true);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0x01, 0xf5, 0x55, 0xa4],
            origPort: 20888,
            origBech32: "tm",
            origFixedSeedsSymbol: "pnSeed6_test",
            origPowLimitIsArith: true);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda],
            origPort: 18444,
            origBech32: "bcrt",
            origFixedSeedsSymbol: null,
            origPowLimitIsArith: false);

        // 3. Ensure the headers the mining loop needs. arith_uint256.h is already included by Myriadcoin's
        //    chainparams.cpp; ensure <cstdio>/<map>/<utility> for the loop's fprintf + static cache.
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        // 4. Genesis: let the daemon mine its own genesis (SHA-256d PoW) for every network. Each
        //    `uint256S("0x...")` genesis-hash assert becomes the self-mining loop; each merkle assert is
        //    dropped. Fail loud if the canonical assert form is not found (wrong base / drift).
        int injected = GenesisHashAssertRx.Count(c);
        if (injected == 0)
        {
            throw new InvalidOperationException(
                "no `assert(consensus.hashGenesisBlock == uint256S(\"0x...\"))` found — wrong base or already patched.");
        }

        c = GenesisHashAssertRx.Replace(c, _ => MiningLoop);
        c = MerkleAssertRx.Replace(c, _ => "/* merkle assert removed for mining */");

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origBech32, string? origFixedSeedsSymbol, bool origPowLimitIsArith)
    {
        // powLimit = target(nBits) so the genesis the daemon mines satisfies the chain's PoW limit
        // (CheckProofOfWork rejects bnTarget > powLimit).
        if (origPowLimitIsArith)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.powLimit\s*=\s*ArithToUint256\(~arith_uint256\(0\)\s*>>\s*\d+\);",
                $"consensus.powLimit = uint256S(\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\");");
        }
        else
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.powLimit\s*=\s*uint256S\(""[0-9a-fA-F]+""\);",
                $"consensus.powLimit = uint256S(\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\");");
        }

        // Genesis call: apply recipe nTime/nBits/reward, preserve nVersion (group 1 — selects sha256d)
        // and zero the nonce (the self-mining loop increments it). Myriadcoin signature:
        // CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward); base reward literal is
        // `1000 * COIN`.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"genesis = CreateGenesisBlock\(\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*(\d+),\s*\d+ \* COIN\);",
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.ParseNBits().ToString(CultureInfo.InvariantCulture)}, ${{1}}, {reward.ToString(CultureInfo.InvariantCulture)});");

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

        // base58 prefixes. Myriadcoin writes `std::vector<unsigned char>(1,N)`; SECRET_KEY is
        // alignment-padded before the '=', so the regex tolerates the spacing.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // bech32 HRP.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"bech32_hrp = \"{origBech32}\";",
            $"bech32_hrp = \"{net.Bech32Hrp}\";");

        // Seed nodes: when configured, drop the base's compiled fixed seeds and DNS seeds and add the
        // configured ones. Myriadcoin main/testnet use the symbol-based fixed-seed line
        // (vFixedSeeds = std::vector<SeedSpec6>(pnSeed6_main, …)); the MVP recipe sets no seeds (a fresh
        // single-box chain mines without peers), so this is only exercised when a recipe supplies them.
        if (origFixedSeedsSymbol is not null && net.Seeds.Count > 0)
        {
            var seedExpr = new StringBuilder();
            foreach (string seed in net.Seeds)
            {
                seedExpr.Append("    vSeeds.emplace_back(\"").Append(seed).Append("\");\n");
            }

            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"vFixedSeeds = std::vector<SeedSpec6>\(pnSeed6_\w+,\s*pnSeed6_\w+ \+ ARRAYLEN\(pnSeed6_\w+\)\);",
                "vFixedSeeds.clear();\n" + seedExpr);
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"vSeeds\.emplace_back\(""[^""]*""\);(\s*//[^\n]*)?",
                string.Empty);
        }

        return c;
    }

    /// <summary>
    /// Renames the output binaries from <c>myriadcoind</c>/<c>myriadcoin-cli</c>/<c>myriadcoin-tx</c> to
    /// the coin's branding in <c>src/Makefile.am</c>. Myriadcoin's <c>myriadcoin-wallet</c> has a
    /// different variable prefix and is left alone.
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
        m = RenameMakefilePrograms(m, "myriadcoin", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    /// <summary>
    /// Renames the autotools daemon/cli/tx triple in <c>src/Makefile.am</c> from
    /// <paramref name="oldBase"/> (e.g. <c>myriadcoin</c>) to <paramref name="newBinaryName"/>. In
    /// automake a program's name appears in <c>bin_PROGRAMS</c> AND as the prefix of its per-program
    /// variables (<c>myriadcoind_SOURCES</c>, <c>myriadcoin_cli_LDADD</c>, … with '-' → '_'), so both are
    /// renamed; RHS source filenames (<c>bitcoin-cli.cpp</c>, <c>*-res.rc</c>) are left untouched so no
    /// files move on disk. Myriadcoin's <c>myriadcoin-wallet</c> has a different prefix and is left alone.
    /// Fail-loud: each rename must match where expected.
    /// </summary>
    private static string RenameMakefilePrograms(string makefile, string oldBase, string newBinaryName)
    {
        string newVar = ToVarPrefix(newBinaryName);

        // bin_PROGRAMS += <program>  (hyphenated form, one per conditional block; whole-token match).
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
    /// Ensures an angle-bracket include is present, inserting it right after the
    /// <c>#include &lt;chainparams.h&gt;</c> line (which Myriadcoin's chainparams.cpp always has).
    /// No-op when already present.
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
            ["algorithm"] = "sha256d",
            ["note"] = "Genesis is mined by the daemon on first start (multi-algo SHA-256d PoW self-mining "
                + "loop; the genesis nVersion selects ALGO_SHA256D, for which GetPoWHash == GetHash). "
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
                ["algorithm"] = "sha256d",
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
        sb.Append("Generated by CoinCreators from Myriadcoin ").Append(spec.BaseVersion)
            .Append(" — original multi-algo proof-of-work, genesis algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Myriadcoin runs five simultaneous PoW algorithms selected per block by bits of `nVersion`");
        sb.AppendLine("(`GetAlgo(nVersion)` reads `nVersion & (7<<9)`). The genesis keeps `nVersion = 2`, which");
        sb.AppendLine("maps to `ALGO_SHA256D`; for that algorithm the multi-algo PoW hash equals the SHA-256d");
        sb.AppendLine("header hash (`GetPoWHash(SHA256D) == GetHash()`), so the genesis is **mined by the daemon**");
        sb.AppendLine("**on first start** by grinding that hash. On first start each network prints a `GENESISMINE`");
        sb.AppendLine("line on stderr — pin those hashes.");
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
