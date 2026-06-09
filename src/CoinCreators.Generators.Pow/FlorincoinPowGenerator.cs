using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Florincoin / FLO clone. FLO is a Litecoin-derived chain on an older Bitcoin Core
/// lineage (pre-0.21, quoted-include style), whose chain parameters live in
/// <c>src/chainparams.cpp</c> and whose binaries (<c>flod</c>/<c>flo-cli</c>/<c>flo-tx</c>) are named
/// in <c>src/Makefile.am</c>. The PoW is <b>Scrypt</b> plus the inherited <b>floData</b> layer (up to
/// 1080 bytes of arbitrary on-chain data per transaction — no genesis work). Scrypt cannot be mined in
/// managed C#, so the genesis is <b>compile-and-mine</b>: each genesis-hash assert in
/// <c>chainparams.cpp</c> is rewritten into a loop that grinds the nonce until the block's own Scrypt
/// PoW hash meets the target, prints the result, and re-sets <c>consensus.hashGenesisBlock</c> — i.e.
/// the daemon mines its own genesis on first start. Modelled closely on
/// <see cref="LitecoinPowGenerator"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Scrypt PoW, like Litecoin.</b> FLO's header hash is SHA-256d (<c>CBlockHeader::GetHash()</c>) but
/// its proof-of-work check uses a separate Scrypt hash — <c>CheckProofOfWork(block.GetPoWHash(), …)</c>
/// where <c>CBlockHeader::GetPoWHash()</c> = <c>scrypt_1024_1_1_256</c> (verified in
/// <c>src/primitives/block.cpp</c> and <c>src/pow.cpp</c>). So the genesis nonce is ground until the
/// <i>Scrypt</i> hash (not the SHA-256d hash) meets the target, or the daemon rejects its own genesis
/// at startup. The injected loop grinds <c>UintToArith256(genesis.GetPoWHash())</c> ≤ target — exactly
/// what <c>CheckProofOfWork</c> compares — then pins
/// <c>consensus.hashGenesisBlock = genesis.GetHash()</c> (the SHA-256d hash the assert expects).
/// </para>
/// <para>
/// <b>Differences from Litecoin's base.</b> FLO is older Bitcoin Core, so includes are quoted
/// (<c>#include "chainparams.h"</c>) — the mining loop's <c>"arith_uint256.h"</c>/<c>&lt;cstdio&gt;</c>
/// are ensured in that style. FLO has <b>no bech32</b> in <c>chainparams.cpp</c>, so no HRP is patched.
/// The genesis helper signature is the canonical
/// <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, genesisReward)</c> (nBits THIRD), but the
/// per-network calls mint <c>100 * COIN</c> (not Litecoin's 50). Binaries are based on <c>flo</c>
/// (<c>flod</c>/<c>flo-cli</c>/<c>flo-tx</c>), not <c>florincoin</c>. Fixed-seed symbols are
/// <c>pnSeed6_main</c>/<c>pnSeed6_test</c>; regtest already clears its seeds. The genesis output pubkey
/// hex is byte-identical to Litecoin's upstream literal (a shared Satoshi-era constant) and is replaced
/// globally with the recipe's key. floData is inherited unchanged.
/// </para>
/// </remarks>
public sealed class FlorincoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // Shared genesis-helper literals (one global edit each). FLO's coinbase quote and the (Satoshi-era,
    // Litecoin-shared) genesis output pubkey hex.
    private const string OrigPszTimestamp =
        "\"Slashdot - 17 June 2013 - Saudi Arabia Set To Ban WhatsApp, Skype\"";

    private const string OrigGenesisOutputHex =
        "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9";

    // FLO-specific genesis mining loop: grind nNonce until the SCRYPT PoW hash meets the target, print
    // the result once, then pin the SHA-256d header hash as hashGenesisBlock. References only
    // `genesis`/`consensus`, which exist in every chainparams network scope. A function-local static
    // cache keyed by (nBits,nTime) memoises the mined nonce so the chain is mined at most once per
    // process even if CMainParams is constructed multiple times. The comparison is on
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

    public BaseChain Base => BaseChain.Florincoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Florincoin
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

        // 2. Per-network identity. FLO's CreateGenesisBlock signature is
        //    (nTime, nNonce, nBits, nVersion, reward); per-network calls mint 100 * COIN.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward, spec,
            origMagic: [0xfd, 0xc0, 0xa5, 0xf1],
            origPort: 7312,
            origPubkeyPrefix: 35,
            origScriptPrefix: 8,
            origSecretPrefix: 163,
            origFixedSeedsSymbol: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward, spec,
            origMagic: [0xfd, 0xc0, 0x5a, 0xf2],
            origPort: 17312,
            origPubkeyPrefix: 115,
            origScriptPrefix: 198,
            origSecretPrefix: 239,
            origFixedSeedsSymbol: "pnSeed6_test");

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward, spec,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda],
            origPort: 17412,
            origPubkeyPrefix: 115,
            origScriptPrefix: 198,
            origSecretPrefix: 239,
            origFixedSeedsSymbol: null);

        // 3. Ensure the headers the mining loop needs. FLO's chainparams.cpp uses quoted includes and
        //    lacks "arith_uint256.h"/<cstdio>; <map>/<utility> are needed for the static cache.
        c = EnsureInclude(c, "\"arith_uint256.h\"");
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        // 4. Genesis: rewrite each hashGenesisBlock assert into the Scrypt mining loop and drop the
        //    merkle asserts. Fail loud if the canonical assert form is not found (wrong base / drift).
        c = InjectScryptMiningLoops(c);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Rewrites every <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> into the FLO
    /// Scrypt mining loop, and removes the <c>hashMerkleRoot</c> asserts (the daemon-mined block
    /// carries the genuine merkle root). One loop is injected per network.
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
        byte[] origMagic, int origPort, int origPubkeyPrefix, int origScriptPrefix, int origSecretPrefix,
        string? origFixedSeedsSymbol)
    {
        // Genesis call: reset nNonce to 0 (the loop grinds it), apply recipe nTime/nBits/reward.
        // FLO signature: CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward); base mints 100*COIN.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"genesis = CreateGenesisBlock\(\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*1,\s*100 \* COIN\);",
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

        // base58 prefixes. FLO aligns the '=' with whitespace on SECRET_KEY, and the value carries a
        // trailing `//comment`, so the regex tolerates surrounding whitespace and matches only up to
        // the closing `);`. SCRIPT_ADDRESS2 / SECRET_KEY2 (FLO compat aliases) are left untouched —
        // they are not among the canonical three the recipe configures.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // FLO has no bech32 HRP in chainparams.cpp — nothing to patch.

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds and wire
        // in the configured ones. FLO uses the older single-arg vSeeds.push_back(CDNSSeedData(...)) in
        // some places, but seeds are only injected when a recipe supplies them; the MVP recipe sets
        // none (regtest passes a null anchor), so a fresh single-box chain mines without peers.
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
    /// Renames the output binaries from <c>flod</c>/<c>flo-cli</c>/<c>flo-tx</c> to the coin's branding
    /// in <c>src/Makefile.am</c>.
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
        m = RenameMakefilePrograms(m, "flo", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    /// <summary>
    /// Renames the autotools daemon/cli/tx triple in <c>src/Makefile.am</c> from
    /// <paramref name="oldBase"/> (e.g. <c>flo</c>) to <paramref name="newBinaryName"/>. In automake a
    /// program's name appears in <c>bin_PROGRAMS</c> AND as the prefix of its per-program variables
    /// (<c>flod_SOURCES</c>, <c>flo_cli_SOURCES</c>, … with '-' → '_'), so both are renamed; RHS source
    /// filenames (<c>bitcoind.cpp</c>, <c>bitcoin-cli.cpp</c>, <c>*-res.rc</c>) are left untouched so no
    /// files move on disk. Fail-loud: each rename must match where expected.
    /// </summary>
    private static string RenameMakefilePrograms(string makefile, string oldBase, string newBinaryName)
    {
        string newVar = ToVarPrefix(newBinaryName);

        // bin_PROGRAMS += <program>  (hyphenated form; whole-token match). FLO puts the cli and tx on
        // one line (`bin_PROGRAMS += flo-cli flo-tx`), which RenameProgramEntry's whole-token match
        // handles.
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
    /// (which FLO's chainparams.cpp always has, in quoted form). No-op when already present.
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
        sb.Append("Generated by CoinCreators from Florincoin ").Append(spec.BaseVersion)
            .Append(" — Scrypt proof-of-work, algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on first start**. FLO's PoW check uses a Scrypt");
        sb.AppendLine("hash (`GetPoWHash()`) distinct from the SHA-256d header hash (`GetHash()`), so the nonce");
        sb.AppendLine("is ground against the Scrypt hash; `consensus.hashGenesisBlock` is then the SHA-256d hash.");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr — pin those hashes.");
        sb.AppendLine("FLO's floData on-chain-data layer is inherited unchanged.");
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
