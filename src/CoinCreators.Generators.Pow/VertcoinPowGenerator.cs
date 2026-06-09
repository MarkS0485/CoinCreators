using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Vertcoin (v23.2) clone. Vertcoin is a Bitcoin-Core-23 lineage autotools project whose
/// chain parameters live in <c>src/chainparams.cpp</c> (not <c>src/kernel/</c>) and whose binaries
/// (<c>vertcoind</c>/<c>vertcoin-cli</c>/<c>vertcoin-tx</c>) are named in <c>src/Makefile.am</c>. Its PoW
/// is the ASIC-resistant <b>Verthash</b> from a fork height, with a chain of <b>legacy</b> algorithms
/// before it (scrypt-N → Lyra2RE → Lyra2REv2 → Lyra2REv3). The genesis is <b>compile-and-mine</b>: the
/// daemon mines its own genesis on the build box.
/// </summary>
/// <remarks>
/// <para>
/// <b>Which hash is ground.</b> The genesis assert is the canonical
/// <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> — i.e. it checks the SHA-256d
/// <i>block header hash</i> (<c>CBlockHeader::GetHash()</c> = <c>SerializeHash</c>), not the PoW hash.
/// Crucially, the genesis block is <b>never PoW-checked at startup</b>: <c>AcceptBlockHeader</c>
/// short-circuits when <c>hash == hashGenesisBlock</c> (it skips <c>CheckBlockHeader</c> →
/// <c>CheckProofOfWork(block.GetPoWHash(nHeight), …)</c>), and <c>LoadGenesisBlock</c> adds the genesis
/// to the index directly via <c>AddToBlockIndex</c> with no PoW validation. So the self-mining loop
/// only has to make the daemon-mined block's SHA-256d header hash satisfy the compact target — exactly
/// the Monacoin/Litecoin model — and it grinds <b>SHA-256d</b> (<c>genesis.GetHash()</c>), <b>not</b>
/// Verthash. The verthash <c>GetPoWHash()</c> (regtest uses Verthash unconditionally; main/testnet use
/// the legacy scrypt-N at height 0) is therefore irrelevant to genesis acceptance.
/// </para>
/// <para>
/// <b>verthash.dat.</b> The daemon's init Step 6b always runs <c>VerthashDatFile::CreateMiningDataFile()</c>
/// at startup, generating the ~1.2 GB <c>verthash.dat</c> in the datadir (a few minutes the first time;
/// re-validated against a fixed hash on subsequent starts). This is unavoidable but does <b>not</b> gate
/// genesis acceptance — the chain reaches height 0 regardless. The regtest self-mine never invokes
/// Verthash because the genesis is not PoW-checked.
/// </para>
/// <para>
/// <b>CreateGenesisBlock signature.</b> Vertcoin's helper is
/// <c>CreateGenesisBlock(nTime, nNonce, nBits, nVersion, genesisReward)</c> — nBits is the THIRD argument
/// (Litecoin form). Each per-network call is rewritten with the recipe's nTime/nBits/reward, nVersion
/// preserved, and nNonce reset to 0 (the loop grinds it).
/// </para>
/// <para>
/// <b>Per-network magic.</b> Vertcoin's networks do not share a uniform <c>pchMessageStart</c> form:
/// mainnet and regtest write hex byte literals (<c>0xfa,0xbf,0xb5,0xda</c> / <c>0xfa,0xbe,0xb5,0xdb</c>),
/// but <b>testnet writes char literals</b> (<c>'v','e','r','t'</c>). The genesis output script is the
/// <i>empty</i> <c>CScript()</c> (no embedded pubkey hex), so there is nothing to repoint there. SigNet
/// derives its magic from the signet challenge via <c>memcpy</c> and is left untouched; its genesis assert
/// is nonetheless converted by the whole-file mining-loop sweep so no network's startup assert can fail.
/// </para>
/// </remarks>
public sealed class VertcoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string ChainParamsBaseRel = "src/chainparamsbase.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // Shared 5-arg-helper genesis literal (one global edit). Vertcoin's genesis output script is the
    // empty CScript(), so there is no genesis-pubkey hex to patch — only the coinbase message.
    private const string OrigPszTimestamp =
        "\"01/09/2014 Germany to Help in Disposal of Syrian Chemical Weapons\"";

    // SHA-256d self-mining loop replacing a genesis-hash assert. References only `genesis`/`consensus`,
    // which exist in every chainparams network scope. A process-static cache keyed by (nBits,nTime)
    // memoises the mined nonce: Vertcoin constructs each network's params several times per process
    // (SetupServerArgs + SelectParams), so this re-uses the first mine instead of re-grinding (and
    // re-printing) each time. The comparison is on UintToArith256(genesis.GetHash()) (SHA-256d), which is
    // what the hashGenesisBlock assert checks; the genesis is never Verthash/legacy-PoW-checked at startup.
    private const string MiningLoop =
        "{ static std::map<std::pair<uint32_t,uint32_t>,std::pair<uint32_t,uint256>> ccCache; "
        + "auto ccKey = std::make_pair(genesis.nBits, genesis.nTime); auto ccIt = ccCache.find(ccKey); "
        + "if (ccIt != ccCache.end()) { genesis.nNonce = ccIt->second.first; consensus.hashGenesisBlock = ccIt->second.second; } "
        + "else { arith_uint256 bnGenTarget; bool fNeg, fOver; bnGenTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetHash()) > bnGenTarget) { ++genesis.nNonce; } "
        + "consensus.hashGenesisBlock = genesis.GetHash(); "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); "
        + "ccCache[ccKey] = std::make_pair(genesis.nNonce, consensus.hashGenesisBlock); } }";

    private static readonly Regex GenesisHashAssertRx = new(
        @"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex MerkleAssertRx = new(
        @"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Vertcoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Vertcoin
            && string.Equals(spec.Algorithm, "verthash", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; SHA-256d genesis self-mining injected (compile-and-mine)"));

            PatchChainParamsBase(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsBaseRel, "RPC ports patched"));

            PatchBinaryNames(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (verthash chain, daemon-mined)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box, so no managed constants are produced.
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

        // 1. Shared genesis-helper coinbase message (global, exactly once).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network identity. Vertcoin's CreateGenesisBlock signature is
        //    (nTime, nNonce, nBits, nVersion, reward) — the Litecoin form. Magic-byte form varies:
        //    main/regtest are hex literals; testnet is char literals ('v','e','r','t').
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagicHex: [0xfa, 0xbf, 0xb5, 0xda], origMagicChars: null,
            origPort: 5889, origBech32: "vtc", origFixedSeeds: "chainparams_seed_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagicHex: null, origMagicChars: ['v', 'e', 'r', 't'],
            origPort: 15889, origBech32: "tvtc", origFixedSeeds: "chainparams_seed_test");

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagicHex: [0xfa, 0xbe, 0xb5, 0xdb], origMagicChars: null,
            origPort: 18444, origBech32: "rvtc", origFixedSeeds: null);

        // 3. Ensure the headers the mining loop needs. Vertcoin's chainparams.cpp includes neither
        //    <arith_uint256.h> nor <cstdio>; <map>/<utility> are ensured too so the static cache compiles.
        c = EnsureInclude(c, "<arith_uint256.h>");
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        // 4. Genesis: rewrite every canonical genesis-hash assert (all four networks, incl. SigNet which
        //    shares the global helper) into the SHA-256d self-mining loop, and drop the merkle asserts.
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
        byte[]? origMagicHex, char[]? origMagicChars,
        int origPort, string origBech32, string? origFixedSeeds)
    {
        // Genesis call: reset nNonce to 0 (the loop grinds it), apply recipe nTime/nBits/reward, preserve
        // nVersion. Vertcoin signature: CreateGenesisBlock(nTime, nNonce, nBits, nVersion, reward).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"(?m)^([ \t]*genesis = CreateGenesisBlock\()\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*(\d+),\s*[^;]*;",
            $"${{1}}{net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.ParseNBits().ToString(CultureInfo.InvariantCulture)}, ${{2}}, {reward.ToString(CultureInfo.InvariantCulture)});");

        // Magic bytes. Replace whichever literal form this network uses with hex byte literals.
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            string origLit = origMagicChars is not null
                ? $"pchMessageStart[{i}] = '{origMagicChars[i]}';"
                : $"pchMessageStart[{i}] = 0x{origMagicHex![i]:x2};";
            c = PatchSetEngine.ReplaceInRegion(c, region,
                origLit,
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        // P2P port.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // base58 prefixes. Vertcoin writes `std::vector<unsigned char>(1,N)`; SECRET_KEY is alignment-
        // padded before '=' (regex tolerates whitespace). Any trailing inline comment is preserved.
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
        // configured ones. regtest has no fixed-seeds anchor, so this only fires on main/testnet. The MVP
        // recipe sets no seeds (a fresh single-box chain mines without peers).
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

        // Bitcoin-Core-23 CreateBaseChainParams uses the 3-arg make_unique<CBaseChainParams>(
        // "<label>", <rpcPort>, <onionPort>) form; only the RPC (middle) port is repointed. Labels:
        // main "" / testnet "testnet3" / regtest "regtest" (signet keeps its base ports). A missing
        // label is a no-op, so only existing entries are repointed.
        c = PatchRpcPort(c, "", spec.Networks["main"].RpcPort);
        c = PatchRpcPort(c, "testnet3", spec.Networks["testnet"].RpcPort);
        c = PatchRpcPort(c, "regtest", spec.Networks["regtest"].RpcPort);

        File.WriteAllText(path, c);
    }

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
    /// Renames the daemon/cli/tx triple from <c>vertcoind</c>/<c>vertcoin-cli</c>/<c>vertcoin-tx</c> to
    /// the coin's branding in the autotools <c>src/Makefile.am</c>. Both the <c>bin_PROGRAMS</c> entries
    /// AND every line-leading per-program automake variable (<c>vertcoind_SOURCES</c>,
    /// <c>vertcoin_cli_LDADD</c>, …) are renamed. Vertcoin's other programs (<c>vertcoin-node</c>,
    /// <c>vertcoin-wallet</c>, <c>vertcoin-util</c>) have different prefixes and are left alone.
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
        m = RenameMakefile(m, "vertcoin", b.BinaryName);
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
    /// <c>#include &lt;chainparams.h&gt;</c> line (which Vertcoin's chainparams.cpp always has). No-op
    /// when already present.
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
            ["algorithm"] = "verthash",
            ["note"] = "Genesis is mined by the daemon on first start (compile-and-mine SHA-256d self-mining "
                + "loop). CBlockHeader::GetHash() is SHA-256d (block identity), which is what the "
                + "hashGenesisBlock assert checks; the genesis is never PoW-checked at startup "
                + "(AcceptBlockHeader short-circuits the genesis hash; LoadGenesisBlock adds it directly), so "
                + "neither Verthash nor the legacy scrypt-N hash is computed for genesis. The daemon still "
                + "generates the ~1.2GB verthash.dat at init Step 6b regardless. Read the GENESISMINE line "
                + "from stderr and pin the printed hash for production checkpoints.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "verthash",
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
        sb.Append("Generated by CoinCreators from Vertcoin ").Append(spec.BaseVersion)
            .Append(" — Proof of Work, PoW algorithm `").Append(spec.Algorithm).AppendLine("` (Verthash).");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box**. `CBlockHeader::GetHash()` is SHA-256d");
        sb.AppendLine("(block identity), which is what the genesis assert checks; the genesis block is never");
        sb.AppendLine("PoW-checked at startup, so neither Verthash nor the legacy scrypt-N hash is involved in");
        sb.AppendLine("genesis acceptance. The daemon still generates the ~1.2GB `verthash.dat` at init Step 6b.");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Vertcoin is a Bitcoin Core 23 autotools tree with FOUR networks");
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
