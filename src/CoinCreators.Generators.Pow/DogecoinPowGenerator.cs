using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Dogecoin (v1.14.9) clone. Dogecoin is Bitcoin Core ~0.21 lineage — an autotools
/// project whose chain parameters live in <c>src/chainparams.cpp</c> and whose binaries
/// (<c>dogecoind</c>/<c>dogecoin-cli</c>/<c>dogecoin-tx</c>) are named in <c>src/Makefile.am</c>. The
/// PoW is <b>Scrypt</b> + AuxPoW merged mining (the AuxPoW layer is inherited; the genesis is a legacy
/// <c>nVersion = 1</c> block with no auxpow, so the genesis is validated by the plain scrypt branch of
/// <c>CheckAuxPowProofOfWork</c>). Scrypt cannot be mined in managed C#, so the genesis is
/// <b>compile-and-mine</b>: each genesis-hash assert in <c>chainparams.cpp</c> is rewritten into a loop
/// that increments the nonce until the block's own scrypt PoW hash meets the target, prints the result,
/// and re-pins <c>consensus.hashGenesisBlock</c> — i.e. the daemon mines its own genesis on first start.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a scrypt grind (exactly like Litecoin)?</b> Dogecoin's header hash is SHA-256d
/// (<c>CPureBlockHeader::GetHash()</c>, what the <c>hashGenesisBlock</c> assert checks) but its
/// proof-of-work check uses a <b>separate scrypt hash</b> — <c>CheckProofOfWork(block.GetPoWHash(), …)</c>
/// where <c>CPureBlockHeader::GetPoWHash()</c> = <c>scrypt_1024_1_1_256(BEGIN(nVersion), …)</c>
/// (<c>src/primitives/pureheader.cpp</c>). <c>CBlock : CBlockHeader : CPureBlockHeader</c>, so
/// <c>genesis.GetPoWHash()</c> is the scrypt hash. The genesis nonce is therefore ground until the
/// <i>scrypt</i> hash (not the SHA-256d hash) meets the target, or the daemon rejects its own genesis at
/// startup ("non-AUX proof of work failed"). This generator injects a mining loop that grinds
/// <c>genesis.GetPoWHash()</c> ≤ target, then pins <c>consensus.hashGenesisBlock = genesis.GetHash()</c>.
/// </para>
/// <para>
/// <b>Dogecoin specifics vs Litecoin.</b> (1) The shared genesis-helper <c>pszTimestamp</c> is
/// <c>"Nintondo"</c> (the genesis output pubkey hex happens to be the same literal Litecoin uses).
/// (2) The per-network <c>CreateGenesisBlock</c> reward is <c>88 * COIN</c> (Litecoin's is
/// <c>50 * COIN</c>). (3) Dogecoin 1.14 has <b>no bech32</b> HRP, so no bech32 patch is applied.
/// (4) Each network keeps three difficulty-era <c>Consensus::Params</c> copies
/// (<c>consensus</c>/<c>digishieldConsensus</c>/<c>auxpowConsensus</c>) whose <c>hashGenesisBlock</c> is
/// mirrored from <c>consensus.hashGenesisBlock</c> <i>before</i> the assert; since those mirror
/// assignments run with the pre-mine (nNonce = 0) hash, the mining loop re-pins all three after grinding.
/// (5) The file uses quoted includes (<c>#include "chainparams.h"</c>), so include-insertion anchors on
/// that quoted form.
/// </para>
/// <para>
/// <b>CreateGenesisBlock signature.</b> Identical to Litecoin:
/// <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, genesisReward)</c> — nBits is the THIRD
/// argument. Each per-network call is rewritten with the recipe's nTime/nBits/reward and nNonce reset
/// to 0 (the loop grinds it). The merkle asserts are dropped (the daemon-mined block carries the genuine
/// merkle root).
/// </para>
/// </remarks>
public sealed class DogecoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // Shared genesis-helper literals (one global edit each).
    private const string OrigPszTimestamp = "\"Nintondo\"";

    // The genesis output pubkey is a raw hex literal passed to ParseHex(...) (no surrounding quotes
    // here — ReplaceGlobalOnce matches the bare hex, which is unique in the file).
    private const string OrigGenesisOutputHex =
        "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9";

    // Dogecoin-specific genesis mining loop: grind nNonce until the SCRYPT PoW hash meets the target,
    // print the result once, then pin the SHA-256d header hash as hashGenesisBlock on ALL three
    // difficulty-era consensus copies (consensus/digishieldConsensus/auxpowConsensus — the latter two
    // were mirrored from the pre-mine hash a few lines above each assert and must be re-pinned).
    // References only `genesis`/`consensus`/`digishieldConsensus`/`auxpowConsensus`, all of which exist
    // in every chainparams network scope.
    //
    // A function-local static cache keyed by (nBits,nTime) memoises the mined nonce: Dogecoin builds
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
        + "ccCache[ccKey] = std::make_pair(genesis.nNonce, consensus.hashGenesisBlock); } "
        + "digishieldConsensus.hashGenesisBlock = consensus.hashGenesisBlock; "
        + "auxpowConsensus.hashGenesisBlock = consensus.hashGenesisBlock; }";

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Dogecoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Dogecoin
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + Scrypt genesis self-mining injected (AuxPoW inherited)"));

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

        // 2. Per-network identity. Dogecoin's CreateGenesisBlock signature is
        //    (nTime, nNonce, nBits, nVersion, reward); base reward literal is `88 * COIN`.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward, spec,
            origMagic: [0xc0, 0xc0, 0xc0, 0xc0],
            origPort: 22556);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward, spec,
            origMagic: [0xfc, 0xc1, 0xb7, 0xdc],
            origPort: 44556);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward, spec,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda],
            origPort: 18444);

        // 3. Ensure the headers the mining loop needs. Dogecoin's chainparams.cpp lacks
        //    <arith_uint256.h>/<cstdio>/<map>/<utility>; insert them after the quoted chainparams.h
        //    include (which the file always has).
        c = EnsureInclude(c, "<arith_uint256.h>");
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        // 4. Genesis: rewrite each hashGenesisBlock assert into the Scrypt mining loop and drop the
        //    merkle asserts. The loop is cheap (a process-static cache mines each distinct genesis at
        //    most once per process; on regtest's max-difficulty target the very first nonce is already
        //    a valid PoW), so the daemon mines its own genesis on first start without re-grinding on
        //    Dogecoin's repeated CMainParams constructions. Fail loud if the canonical assert form is
        //    not found (wrong base / drift).
        c = InjectScryptMiningLoops(c);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Rewrites every <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> into the Scrypt
    /// mining loop, and removes the <c>hashMerkleRoot</c> asserts (the daemon-mined block carries the
    /// genuine merkle root). One loop is injected per network.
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
        byte[] origMagic, int origPort)
    {
        // Genesis call: reset nNonce to 0 (the loop grinds it), apply recipe nTime/nBits/reward.
        // Dogecoin signature: CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward); base reward
        // literal is `88 * COIN`.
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

        // base58 prefixes. Dogecoin writes `std::vector<unsigned char>(1,N)` with alignment spacing
        // before the value on SECRET_KEY, so the regex tolerates whitespace.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // No bech32: Dogecoin 1.14 has no bech32 HRP — skip that patch entirely.

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds and
        // wire in the configured ones. The MVP recipe sets no seeds (a fresh single-box chain mines
        // without peers), so this is only exercised when a recipe supplies seedNodes.
        if (net.Seeds.Count > 0)
        {
            // Dogecoin uses per-network pnSeed6_* fixed-seed symbols (pnSeed6_main / pnSeed6_test);
            // regtest already calls vFixedSeeds.clear(). Replace the symbol-based fixed-seed line in
            // whichever network supplies seeds.
            var seedExpr = new StringBuilder();
            foreach (string seed in net.Seeds)
            {
                seedExpr.Append("    vSeeds.push_back(CDNSSeedData(\"").Append(seed).Append("\", \"").Append(seed).Append("\"));\n");
            }

            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"vFixedSeeds = std::vector<SeedSpec6>\(pnSeed6_\w+,\s*pnSeed6_\w+ \+ ARRAYLEN\(pnSeed6_\w+\)\);",
                "vFixedSeeds.clear();\n" + seedExpr);
        }

        return c;
    }

    /// <summary>
    /// Renames the output binaries from <c>dogecoind</c>/<c>dogecoin-cli</c>/<c>dogecoin-tx</c> to the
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
        m = RenameMakefilePrograms(m, "dogecoin", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    /// <summary>
    /// Renames the autotools daemon/cli/tx triple in <c>src/Makefile.am</c> from
    /// <paramref name="oldBase"/> (e.g. <c>dogecoin</c>) to <paramref name="newBinaryName"/>. In
    /// automake a program's name appears in <c>bin_PROGRAMS</c> AND as the prefix of its per-program
    /// variables (<c>dogecoind_SOURCES</c>, <c>dogecoin_cli_LDADD</c>, … with '-' → '_'), so both are
    /// renamed; RHS source filenames (<c>bitcoin-cli.cpp</c>, <c>*-res.rc</c>) are left untouched so no
    /// files move on disk. Fail-loud: each rename must match where expected.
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
    /// <c>#include "chainparams.h"</c> line (which Dogecoin's chainparams.cpp always has, in quoted
    /// form). No-op when already present.
    /// </summary>
    private static string EnsureInclude(string c, string header)
    {
        string directive = $"#include {header}";
        if (c.Contains(directive, StringComparison.Ordinal))
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include \"chainparams.h\"",
            "#include \"chainparams.h\"\n" + directive);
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
        sb.Append("Generated by CoinCreators from Dogecoin ").Append(spec.BaseVersion)
            .Append(" — Scrypt proof-of-work + AuxPoW merged mining, algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on first start**. Dogecoin's PoW check uses a Scrypt");
        sb.AppendLine("hash (`GetPoWHash()`) distinct from the SHA-256d header hash (`GetHash()`), so the nonce");
        sb.AppendLine("is ground against the Scrypt hash; `consensus.hashGenesisBlock` is then the SHA-256d hash.");
        sb.AppendLine("The genesis is a legacy (`nVersion = 1`) block, so AuxPoW does not affect it.");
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
