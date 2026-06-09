using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Litecoin (v0.21.5.5) clone. Litecoin is Bitcoin Core 0.21 lineage — an autotools
/// project whose chain parameters live in <c>src/chainparams.cpp</c> (not <c>src/kernel/</c>) and
/// whose binaries (<c>litecoind</c>/<c>litecoin-cli</c>/<c>litecoin-tx</c>) are named in
/// <c>src/Makefile.am</c>. The PoW is <b>Scrypt</b>, which cannot be mined in managed C#, so the
/// genesis is <b>compile-and-mine</b>: each genesis-hash assert in <c>chainparams.cpp</c> is rewritten
/// into a loop that increments the nonce until the block's own PoW hash meets the target, prints the
/// result, and re-sets <c>consensus.hashGenesisBlock</c> — i.e. the daemon mines its own genesis on
/// first start.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not the shared GenesisH0 helper?</b> That helper mines against
/// <c>genesis.GetHash()</c>, which is the SHA-256d <i>block header hash</i> (what the
/// <c>hashGenesisBlock</c> assert checks). That is correct for Dash/PIVX/Ravencoin because their
/// daemon validates a block's PoW with that same exotic <c>GetHash()</c>. Litecoin is different: its
/// header hash is SHA-256d (<c>GetHash()</c>) but its <b>proof-of-work check uses a separate Scrypt
/// hash</b> — <c>CheckProofOfWork(block.GetPoWHash(), …)</c> where
/// <c>CBlockHeader::GetPoWHash()</c> = <c>scrypt_1024_1_1_256</c>. So the genesis nonce must be ground
/// until the <i>Scrypt</i> hash (not the SHA-256d hash) meets the target, or the daemon rejects its
/// own genesis at startup ("proof of work failed"). This generator therefore injects a Litecoin-specific
/// mining loop that grinds <c>genesis.GetPoWHash()</c> ≤ target, then pins
/// <c>consensus.hashGenesisBlock = genesis.GetHash()</c> (the SHA-256d hash the assert and the rest of
/// the code expect).
/// </para>
/// <para>
/// The loop needs <c>arith_uint256</c>/<c>UintToArith256</c> (for <c>SetCompact</c> and the comparison)
/// and <c>fprintf</c>; Litecoin's <c>chainparams.cpp</c> includes neither <c>&lt;arith_uint256.h&gt;</c>
/// nor <c>&lt;cstdio&gt;</c>, so both are ensured. Litecoin uses the canonical
/// <c>assert(consensus.hashGenesisBlock == uint256S("0x&lt;64-hex&gt;"))</c> form, so the assert regex
/// matches directly. The merkle asserts are dropped (the daemon-mined block carries the genuine merkle
/// root). Litecoin's MWEB feature is inherited unchanged.
/// </para>
/// <para>
/// <b>CreateGenesisBlock signature.</b> Litecoin's helper is
/// <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, genesisReward)</c> — nBits is the THIRD
/// argument (unlike some Dash forks). Each per-network call is rewritten with the recipe's nTime/nBits/
/// reward and nNonce reset to 0 (the loop grinds it).
/// </para>
/// </remarks>
public sealed class LitecoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // Shared genesis-helper literals (one global edit each).
    private const string OrigPszTimestamp =
        "\"NY Times 05/Oct/2011 Steve Jobs, Apple’s Visionary, Dies at 56\"";

    // The genesis output pubkey is a raw hex literal passed to ParseHex(...) (no surrounding quotes
    // here — ReplaceGlobalOnce matches the bare hex, which is unique in the file).
    private const string OrigGenesisOutputHex =
        "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9";

    // Litecoin-specific genesis mining loop: grind nNonce until the SCRYPT PoW hash meets the target,
    // print the result once, then pin the SHA-256d header hash as hashGenesisBlock. References only
    // `genesis`/`consensus`, which exist in every chainparams network scope.
    //
    // A function-local static cache keyed by (nBits,nTime) memoises the mined nonce: Litecoin builds
    // CMainParams several times per process (SetupServerArgs + SelectParams), and this re-uses the
    // first mine instead of re-grinding (and re-printing) each time. The comparison is on
    // UintToArith256(GetPoWHash()) — exactly what CheckProofOfWork uses — so the mined block passes the
    // daemon's own PoW check at runtime.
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

    public BaseChain Base => BaseChain.Litecoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Litecoin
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + Scrypt genesis self-mining injected"));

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

        // 2. Per-network identity. Litecoin's CreateGenesisBlock signature is
        //    (nTime, nNonce, nBits, nVersion, reward).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward, spec,
            origMagic: [0xfb, 0xc0, 0xb6, 0xdb],
            origPort: 9333,
            origBech32Hrp: "ltc",
            origFixedSeedsSymbol: "chainparams_seed_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward, spec,
            origMagic: [0xfd, 0xd2, 0xc8, 0xf1],
            origPort: 19335,
            origBech32Hrp: "tltc",
            origFixedSeedsSymbol: "chainparams_seed_test");

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward, spec,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda],
            origPort: 19444,
            origBech32Hrp: "rltc",
            origFixedSeedsSymbol: null);

        // 3. Ensure the headers the mining loop needs. Litecoin's chainparams.cpp lacks
        //    <arith_uint256.h>/<cstdio>; <map>/<utility> are pulled in transitively, but ensure them
        //    too so the static cache compiles even if an upstream include is dropped.
        c = EnsureInclude(c, "<arith_uint256.h>");
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        // 4. Genesis: rewrite each hashGenesisBlock assert into the Scrypt mining loop and drop the
        //    merkle asserts. The loop is cheap (a process-static cache mines each distinct genesis at
        //    most once per process; on regtest's max-difficulty target the very first nonce is already
        //    a valid PoW), so the daemon mines its own genesis on first start without re-grinding on
        //    Litecoin's repeated CMainParams constructions. Fail loud if the canonical assert form is
        //    not found (wrong base / drift).
        c = InjectScryptMiningLoops(c);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Rewrites every <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> into the
    /// Litecoin Scrypt mining loop, and removes the <c>hashMerkleRoot</c> asserts (the daemon-mined
    /// block carries the genuine merkle root). One loop is injected per network.
    /// </summary>
    private static string InjectScryptMiningLoops(string c)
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
        string c, string region, NetworkSpec net, long reward, CoinSpec spec,
        byte[] origMagic, int origPort, string origBech32Hrp, string? origFixedSeedsSymbol)
    {
        // Genesis call: reset nNonce to 0 (the loop grinds it), apply recipe nTime/nBits/reward.
        // Litecoin signature: CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"genesis = CreateGenesisBlock\(\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*1,\s*50 \* COIN\);",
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

        // base58 prefixes. Litecoin writes `std::vector<unsigned char>(1,N)` with alignment spacing
        // before the '=' on SECRET_KEY, so the regex tolerates whitespace. SCRIPT_ADDRESS2 (the
        // legacy/deprecated P2SH prefix) is left untouched — it is a Litecoin-specific compat alias,
        // not one of the canonical three the recipe configures.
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

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds and
        // wire in the configured ones. Litecoin uses the two-arg SeedSpec6 emplace form. The MVP
        // recipe sets no seeds (regtest passes a null anchor); a fresh single-box chain mines without
        // peers, so this is only exercised when a recipe supplies seedNodes.
        if (origFixedSeedsSymbol is not null && net.Seeds.Count > 0)
        {
            var seedExpr = new StringBuilder();
            foreach (string seed in net.Seeds)
            {
                seedExpr.Append("    vSeeds.emplace_back(\"").Append(seed).Append("\");\n");
            }

            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeedsSymbol}, {origFixedSeedsSymbol} + ARRAYLEN({origFixedSeedsSymbol}));",
                "vFixedSeeds.clear();\n" + seedExpr);
        }

        return c;
    }

    /// <summary>
    /// Renames the output binaries from <c>litecoind</c>/<c>litecoin-cli</c>/<c>litecoin-tx</c> to the
    /// coin's branding in <c>src/Makefile.am</c>. Litecoin's other programs (<c>litecoin-node</c>,
    /// <c>litecoin-wallet</c>) have different variable prefixes and are left alone.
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
        m = RenameMakefilePrograms(m, "litecoin", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    /// <summary>
    /// Renames the autotools daemon/cli/tx triple in <c>src/Makefile.am</c> from
    /// <paramref name="oldBase"/> (e.g. <c>litecoin</c>) to <paramref name="newBinaryName"/>. In
    /// automake a program's name appears in <c>bin_PROGRAMS</c> AND as the prefix of its per-program
    /// variables (<c>litecoind_SOURCES</c>, <c>litecoin_cli_LDADD</c>, … with '-' → '_'), so both are
    /// renamed; RHS source filenames (<c>bitcoin-cli.cpp</c>, <c>*-res.rc</c>) are left untouched so no
    /// files move on disk. Litecoin's other programs (<c>litecoin-node</c>/<c>litecoin-wallet</c>) have
    /// different prefixes and are left alone. Fail-loud: each rename must match where expected.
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
    /// <c>#include &lt;chainparams.h&gt;</c> line (which Litecoin's chainparams.cpp always has).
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
            ["algorithm"] = "scrypt",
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
        sb.Append("Generated by CoinCreators from Litecoin ").Append(spec.BaseVersion)
            .Append(" — Scrypt proof-of-work, algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on first start**. Litecoin's PoW check uses a Scrypt");
        sb.AppendLine("hash (`GetPoWHash()`) distinct from the SHA-256d header hash (`GetHash()`), so the nonce");
        sb.AppendLine("is ground against the Scrypt hash; `consensus.hashGenesisBlock` is then the SHA-256d hash.");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr — pin those hashes.");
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
