using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a DigiByte (v8.26.2) clone. DigiByte is a Bitcoin-Core-26 lineage tree — an autotools
/// project whose chain parameters live in <c>src/kernel/chainparams.cpp</c> (like Monacoin) and whose
/// binaries (<c>digibyted</c>/<c>digibyte-cli</c>/<c>digibyte-tx</c>) are named in
/// <c>src/Makefile.am</c>. DigiByte is a MULTI-ALGO chain (sha256d/scrypt/skein/qubit/odocrypt) but
/// the <b>genesis is mined with Scrypt</b>, which cannot be mined in managed C#, so the genesis is
/// <b>compile-and-mine</b>: each genesis-hash assert in <c>chainparams.cpp</c> is rewritten into a loop
/// that grinds the nonce until the block's own PoW hash meets the target, prints the result, and pins
/// <c>consensus.hashGenesisBlock</c> — i.e. the daemon mines its own genesis on first start.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the Scrypt grind is required (like Litecoin, unlike Monacoin).</b> DigiByte has no single
/// <c>GetPoWHash()</c>; instead the multi-algo PoW hash is <c>CBlockHeader::GetPoWAlgoHash(const
/// Consensus::Params&amp;)</c>, which dispatches on <c>nVersion &amp; BLOCK_VERSION_ALGO</c>. The genesis
/// uses <c>nVersion = 1</c>, and <c>1 &amp; (15&lt;&lt;8) == 0 == BLOCK_VERSION_SCRYPT</c>, so the genesis
/// PoW algorithm is Scrypt. The block <i>identity</i> hash <c>GetHash()</c> is plain SHA-256d (what the
/// <c>hashGenesisBlock</c> assert checks), but the daemon's PoW check is
/// <c>CheckProofOfWork(block.GetPoWAlgoHash(consensus), block.nBits, consensus)</c> in
/// <c>CheckBlockHeader</c> (src/validation.cpp). So the genesis nonce must be ground until the
/// <i>Scrypt</i> hash (not the SHA-256d hash) meets the target, then <c>hashGenesisBlock</c> is pinned to
/// the SHA-256d <c>GetHash()</c> the rest of the code expects. The mining loop therefore grinds
/// <c>genesis.GetPoWAlgoHash(consensus)</c> — <c>consensus</c> is in scope in every network ctor.
/// </para>
/// <para>
/// <c>CheckProofOfWork</c> also rejects a target above <c>powLimit</c>, so each network's
/// <c>consensus.powLimit</c> is repointed to the recipe's nBits target (DigiByte main/testnet write it as
/// <c>ArithToUint256(~arith_uint256(0) &gt;&gt; 20)</c>; signet/regtest as <c>uint256S("...")</c>). The
/// loop is cheap on regtest's max-difficulty target (the very first nonce is typically already valid).
/// </para>
/// <para>
/// DigiByte's <c>CreateGenesisBlock</c> 2-arg helper hard-codes the genesis output script as
/// <c>CScript() &lt;&lt; 0x0 &lt;&lt; OP_CHECKSIG</c> (an empty pubkey — there is NO pubkey hex literal to
/// patch, unlike Litecoin/Monacoin), so only the coinbase <c>pszTimestamp</c> is repointed. The
/// per-network helper call is <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward)</c> with a
/// plain-integer reward.
/// </para>
/// <para>
/// DigiByte defines FOUR network classes (<c>CMainParams</c>, <c>CTestNetParams</c>, <c>SigNetParams</c>,
/// <c>CRegTestParams</c>). The recipe supplies the three canonical networks (main/testnet/regtest);
/// SigNet keeps its base identity (its magic is derived from the signet challenge via
/// <c>std::copy_n</c>, so there is no <c>pchMessageStart</c> literal to patch) but shares the global
/// genesis helper, so the whole-file assert sweep converts its genesis assert into the mining loop too —
/// no network's startup assert or PoW check can fail. <c>arith_uint256.h</c> is already included by
/// DigiByte's chainparams.cpp; only <c>&lt;cstdio&gt;</c> is ensured for <c>fprintf</c>.
/// </para>
/// </remarks>
public sealed class DigiBytePowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/kernel/chainparams.cpp";
    private const string ChainParamsBaseRel = "src/chainparamsbase.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // Shared genesis-helper literal (one global edit). The genesis output script is hard-coded as
    // CScript() << 0x0 << OP_CHECKSIG (empty pubkey), so there is no pubkey hex literal to patch.
    private const string OrigPszTimestamp =
        "\"USA Today: 10/Jan/2014, Target: Data stolen from up to 110M customers\"";

    // DigiByte-specific genesis mining loop: grind nNonce until the multi-algo PoW hash (Scrypt for the
    // genesis's nVersion=1) meets the target, print the result once, then pin the SHA-256d header hash as
    // hashGenesisBlock. References only `genesis`/`consensus`, which exist in every chainparams network
    // scope. A function-local static cache keyed by (nBits,nTime) memoises the mined nonce: DigiByte
    // constructs each params object several times per process, and this re-uses the first mine instead of
    // re-grinding (and re-printing) each time. The comparison is on UintToArith256(GetPoWAlgoHash(consensus))
    // — exactly what CheckProofOfWork checks — so the mined block passes the daemon's own PoW check.
    private const string MiningLoop =
        "{ static std::map<std::pair<uint32_t,uint32_t>,std::pair<uint32_t,uint256>> ccCache; "
        + "auto ccKey = std::make_pair(genesis.nBits, genesis.nTime); auto ccIt = ccCache.find(ccKey); "
        + "if (ccIt != ccCache.end()) { genesis.nNonce = ccIt->second.first; consensus.hashGenesisBlock = ccIt->second.second; } "
        + "else { arith_uint256 bnTarget; bool fNeg, fOver; bnTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetPoWAlgoHash(consensus)) > bnTarget) { ++genesis.nNonce; } "
        + "consensus.hashGenesisBlock = genesis.GetHash(); "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u powhash=%s hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetPoWAlgoHash(consensus).ToString().c_str(), "
        + "genesis.GetHash().ToString().c_str(), genesis.hashMerkleRoot.ToString().c_str()); "
        + "ccCache[ccKey] = std::make_pair(genesis.nNonce, consensus.hashGenesisBlock); } }";

    // DigiByte (Core 26) uses the old uint256S("0x...") assert form. Every hashGenesisBlock assert
    // becomes the mining loop; every merkle assert is dropped (the daemon-mined block carries the
    // genuine merkle root).
    private static readonly Regex GenesisHashAssertRx = new(
        @"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex MerkleAssertRx = new(
        @"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.DigiByte;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.DigiByte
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; Scrypt multi-algo genesis self-mining injected (compile-and-mine)"));

            PatchChainParamsBase(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsBaseRel, "RPC ports patched"));

            PatchBinaryNames(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (scrypt, daemon-mined)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box (Scrypt), not in C#: no managed constants.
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

        // 1. Shared genesis-helper coinbase string (global, exactly once).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network identity for the three networks with literal pchMessageStart bytes (SigNet
        //    derives its magic from the signet challenge via std::copy_n, so it is left untouched).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0xfa, 0xc3, 0xb6, 0xda], origPort: 12024,
            origBech32: "dgb", origFixedSeeds: "chainparams_seed_main",
            origPowLimitIsArith: true,
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xfd, 0xc8, 0xbd, 0xdd], origPort: 12026,
            origBech32: "dgbt", origFixedSeeds: "chainparams_seed_test",
            origPowLimitIsArith: true,
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 18444,
            origBech32: "dgbrt", origFixedSeeds: null,
            origPowLimitIsArith: false,
            spec.Economics, spec.Difficulty);

        // 2b. SigNet: not configured by the recipe, but `SetupServerArgs` constructs ALL FOUR network
        //     params at startup (init.cpp builds MAIN/TESTNET/SIGNET/REGTEST for help defaults), so its
        //     genesis is daemon-mined too. Repoint its genesis nBits to the easy regtest target (and
        //     powLimit to match) so its Scrypt grind is instant — otherwise its base difficulty target
        //     (0x1e0377ae) would make every daemon start grind Scrypt for minutes before reaching init.
        //     The nonce is zeroed (the loop grinds it); nVersion (1 -> Scrypt) is preserved.
        uint signetEasyNBits = spec.Networks["regtest"].ParseNBits();
        c = PatchSetEngine.ReplaceInRegionRegex(c, "class SigNetParams",
            @"genesis = CreateGenesisBlock\(\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*(\d+),\s*\d+\);",
            $"genesis = CreateGenesisBlock(1598918400, 0, {signetEasyNBits.ToString(CultureInfo.InvariantCulture)}, ${{1}}, 8000);");
        c = PatchSetEngine.ReplaceInRegionRegex(c, "class SigNetParams",
            @"consensus\.powLimit\s*=\s*uint256S\(""[0-9a-fA-F]+""\);",
            $"consensus.powLimit = uint256S(\"{PowLimitFormatter.ToUint256Hex(signetEasyNBits)}\");");

        // 3. Genesis: let the daemon mine its own genesis (Scrypt PoW) for EVERY network, including
        //    SigNet which shares the global helper. Each `uint256S("0x...")` genesis-hash assert becomes
        //    the self-mining loop; each merkle assert is dropped. arith_uint256.h is already included by
        //    DigiByte's chainparams.cpp; ensure <cstdio>/<map>/<utility> for the loop's fprintf + cache.
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        int injected = GenesisHashAssertRx.Count(c);
        if (injected == 0)
        {
            throw new PatchAnchorException(
                "no `assert(consensus.hashGenesisBlock == uint256S(\"0x...\"))` found — wrong base or already patched.");
        }

        c = GenesisHashAssertRx.Replace(c, _ => MiningLoop);
        c = MerkleAssertRx.Replace(c, _ => "/* merkle assert removed for mining */");

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort,
        string origBech32, string? origFixedSeeds, bool origPowLimitIsArith,
        EconomicsSpec? economics, DifficultySpec? difficulty)
    {
        // powLimit = target(nBits) so the genesis the daemon mines satisfies the chain's PoW limit
        // (CheckProofOfWork rejects bnTarget > powLimit). DigiByte main/testnet write powLimit as
        // ArithToUint256(~arith_uint256(0) >> 20); signet/regtest as uint256S("...") (no 0x prefix).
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

        // Genesis call: apply recipe nTime/nBits/reward, preserve nVersion (1) and zero the nonce
        // (the self-mining loop increments it). DigiByte signature:
        // CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward) with a plain-integer reward.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"genesis = CreateGenesisBlock\(\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*(\d+),\s*\d+\);",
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

        // base58 prefixes. DigiByte writes `std::vector<unsigned char>(1,N)` (no space after the comma);
        // SECRET_KEY is alignment-padded before the '=', so the regex tolerates the spacing and any
        // trailing inline comment is left intact (only the value literal is replaced).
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
            $"bech32_hrp = \"{origBech32}\";", $"bech32_hrp = \"{net.Bech32Hrp}\";");

        // Seed nodes: when configured, drop the base's compiled fixed seeds AND DNS seeds and add the
        // configured ones (so a fresh chain can bootstrap off the build server). regtest has no
        // fixed-seeds anchor, so this only fires on main/testnet.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            var sb = new StringBuilder("vFixedSeeds.clear();\n        vSeeds.clear();");
            foreach (string seed in net.Seeds)
            {
                sb.Append("\n        vSeeds.emplace_back(\"").Append(seed).Append("\");");
            }

            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<uint8_t>(std::begin({origFixedSeeds}), std::end({origFixedSeeds}));",
                sb.ToString());
        }

        // --- Optional economics knobs (applied only when the recipe field is non-null) ---
        if (economics?.SubsidyHalvingIntervalBlocks is { } halvingInterval)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nSubsidyHalvingInterval\s*=\s*\d+;",
                $"consensus.nSubsidyHalvingInterval = {halvingInterval.ToString(CultureInfo.InvariantCulture)};");
        }

        // --- Optional difficulty knobs ---
        if (difficulty?.AllowMinDifficultyBlocks is { } allowMin)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.fPowAllowMinDifficultyBlocks\s*=\s*(?:true|false);",
                $"consensus.fPowAllowMinDifficultyBlocks = {(allowMin ? "true" : "false")};");
        }

        if (difficulty?.NoRetargeting is { } noRetarget)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.fPowNoRetargeting\s*=\s*(?:true|false);",
                $"consensus.fPowNoRetargeting = {(noRetarget ? "true" : "false")};");
        }

        return c;
    }

    private static void PatchChainParamsBase(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsBaseRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string c = File.ReadAllText(path);

        // DigiByte's CreateBaseChainParams uses the 3-arg form
        // `make_unique<CBaseChainParams>("<label>", <rpcPort>, <onionPort>)`; only the RPC (middle)
        // port is repointed, the onion port is preserved. Labels: main "" / testnet "testnet4"
        // / regtest "regtest" (the SIGNET entry keeps its base ports).
        c = PatchRpcPort(c, "", spec.Networks["main"].RpcPort);
        c = PatchRpcPort(c, "testnet4", spec.Networks["testnet"].RpcPort);
        c = PatchRpcPort(c, "regtest", spec.Networks["regtest"].RpcPort);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Replaces the RPC (middle) port in a 3-arg
    /// <c>make_unique&lt;CBaseChainParams&gt;("&lt;label&gt;", &lt;rpcPort&gt;, &lt;onionPort&gt;)</c>
    /// entry, leaving the onion port untouched. Tolerant: a missing label is a no-op.
    /// </summary>
    private static string PatchRpcPort(string c, string label, int rpcPort)
    {
        string pattern =
            $"(?<lead>CBaseChainParams>\\(\"{Regex.Escape(label)}\", )\\d+(?<tail>, \\d+\\))";
        var rx = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(5));
        return rx.IsMatch(c)
            ? rx.Replace(c, m => m.Groups["lead"].Value + rpcPort.ToString(CultureInfo.InvariantCulture) + m.Groups["tail"].Value)
            : c;
    }

    /// <summary>
    /// Renames the daemon/cli/tx triple from <c>digibyted</c>/<c>digibyte-cli</c>/<c>digibyte-tx</c> to
    /// the coin's branding in the autotools <c>src/Makefile.am</c>. Automake derives a program's build
    /// inputs from variables whose name is the program name with non-alphanumerics turned into <c>_</c>
    /// (e.g. <c>digibyted_SOURCES</c>, <c>digibyte_cli_LDADD</c>), so BOTH the <c>bin_PROGRAMS</c> entries
    /// AND every line-leading per-program variable are renamed. RHS source filenames
    /// (<c>digibyted.cpp</c>, the generic <c>digibyte_daemon_sources</c> helper variable, <c>*-res.rc</c>)
    /// are left untouched so no files move on disk. The build then emits <c>{binaryName}d</c> as the
    /// daemon target.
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
        m = RenameMakefile(m, "digibyte", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    private static string RenameMakefile(string makefile, string oldBase, string newBinaryName)
    {
        // bin_PROGRAMS program names (hyphenated form). Each of the three is renamed exactly once.
        string m = RenameProgramEntry(makefile, oldBase + "d", newBinaryName + "d");
        m = RenameProgramEntry(m, oldBase + "-cli", newBinaryName + "-cli");
        m = RenameProgramEntry(m, oldBase + "-tx", newBinaryName + "-tx");

        // Per-program automake variables (prefix form: '-' -> '_'). Rename by prefix, any suffix.
        string newVar = ToVarPrefix(newBinaryName);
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
    /// <c>#include &lt;kernel/chainparams.h&gt;</c> line (which DigiByte's chainparams.cpp always has).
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
            "#include <kernel/chainparams.h>",
            "#include <kernel/chainparams.h>\n" + directive);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "scrypt",
            ["note"] = "Genesis is mined by the daemon on first start (Scrypt PoW self-mining loop). "
                + "DigiByte is multi-algo; the genesis uses nVersion=1 which selects Scrypt via "
                + "GetPoWAlgoHash(consensus). CBlockHeader::GetHash() is SHA-256d (block identity) and is "
                + "what hashGenesisBlock is pinned to. Read the GENESISMINE line from stderr and pin the "
                + "printed hash/nonce/powhash for production checkpoints.",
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
        sb.Append("Generated by CoinCreators from DigiByte ").Append(spec.BaseVersion)
            .Append(" — multi-algo proof-of-work; genesis algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on first start**. DigiByte is multi-algo: the genesis");
        sb.AppendLine("block uses `nVersion = 1`, which selects Scrypt via `GetPoWAlgoHash(consensus)`. The nonce");
        sb.AppendLine("is ground against the Scrypt PoW hash (what `CheckProofOfWork` validates), and");
        sb.AppendLine("`consensus.hashGenesisBlock` is then the SHA-256d header hash (`GetHash()`).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("DigiByte is a Bitcoin Core 26 autotools tree with FOUR networks");
        sb.AppendLine("(main/testnet/signet/regtest); only main/testnet/regtest are re-identified.");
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
            sb.Append("- bech32 HRP: ").AppendLine(net.Bech32Hrp);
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
