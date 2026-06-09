using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Monacoin (Core 25, autotools) clone. Monacoin's <c>GetPoWHash()</c> is Lyra2REv2
/// (scrypt before the DGW switch), which cannot be mined in managed C#, so the genesis is
/// <b>compile-and-mine</b>: every genesis-hash assert in <c>src/kernel/chainparams.cpp</c> is
/// rewritten into a SHA-256d self-mining loop so the <i>daemon mines its own
/// genesis on the build box</i>, then the chain identity (coinbase message, output pubkey, network
/// magic, P2P port, base58 prefixes, bech32 HRP, powLimit, block reward) is patched and the
/// daemon/cli/tx binaries are rebranded in <c>src/Makefile.am</c>.
/// </summary>
/// <remarks>
/// <para>
/// Monacoin is a Bitcoin-Core-25 tree, so unlike Groestlcoin (v29 CMake, the new <c>uint256{"..."}</c>
/// assert form) its chainparams live in <c>src/kernel/chainparams.cpp</c> but its genesis asserts use
/// the older <c>uint256S("0x...")</c> form — and it
/// builds with autotools, so branding is done the Ravencoin way via <c>src/Makefile.am</c> program
/// renaming rather than CMake <c>OUTPUT_NAME</c>.
/// </para>
/// <para>
/// Why the Lyra2REv2 PoW does not block startup: <c>CBlockHeader::GetHash()</c> is plain SHA-256d
/// (<c>SerializeHash</c>); the Lyra2REv2/scrypt hash is a <i>separate</i> <c>GetPoWHash()</c> used only
/// by <c>CheckProofOfWork</c>. The genesis-block assert compares <c>consensus.hashGenesisBlock ==
/// genesis.GetHash()</c> — SHA-256d — and the startup path (<c>AcceptBlockHeader</c> short-circuits for
/// the genesis hash; <c>LoadGenesisBlock</c> adds it to the index directly) never runs
/// <c>CheckProofOfWork</c> on the genesis. So the SHA-256d self-mining loop is sufficient and no
/// algorithm-specific preamble (cf. Ravencoin's KAWPOW) is required.
/// </para>
/// <para>
/// Monacoin defines FOUR network classes in <c>src/kernel/chainparams.cpp</c>: <c>CMainParams</c>,
/// <c>CTestNetParams</c>, <c>SigNetParams</c>, <c>CRegTestParams</c>. The recipe supplies the three
/// canonical networks (main/testnet/regtest); SigNet keeps the base identity (its magic is derived
/// from the signet challenge via <c>memcpy</c>, so there is no <c>pchMessageStart</c> literal to
/// patch) but shares the global genesis helper, so the whole-file mining-loop sweep
/// converts its genesis assert into the mining loop too — no network's startup assert can fail.
/// </para>
/// </remarks>
public sealed class MonacoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/kernel/chainparams.cpp";
    private const string ChainParamsBaseRel = "src/chainparamsbase.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // The shared 3-arg-helper genesis literals (one global edit each). pszTimestamp is the Monacoin
    // Year-End Jumbo Lottery coinbase; the output pubkey is wrapped in ParseHex(...) (not the v29
    // _hex literal), so the unique hex string itself is the anchor.
    private const string OrigPszTimestamp =
        "\"Dec. 31th 2013 Japan, The winning numbers of the 2013 Year-End Jumbo Lottery:23-130916\"";
    private const string OrigGenesisPubKey =
        "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9";

    // The C++ self-mining loop replacing a genesis-hash assert. References only `genesis`/`consensus`,
    // which exist in every chainparams network scope. It spins the nonce until the block's own SHA-256d
    // GetHash() meets the compact target (genesis.nBits), prints a GENESISMINE line, and pins the hash.
    // (Mirrors the Groestlcoin/GenesisH0 loop; inlined here because this project does not reference
    // CoinCreators.Generators.Common.)
    private const string MiningLoop =
        "{ arith_uint256 bnGenTarget; bool fNeg, fOver; bnGenTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetHash()) > bnGenTarget) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); consensus.hashGenesisBlock = genesis.GetHash(); }";

    // Old uint256S("0x...") assert form used by Monacoin (Core 25). The genesis-hash assert becomes
    // the mining loop; the merkle assert is dropped (regtest's is already commented out).
    private static readonly Regex GenesisHashAssertRx = new(
        @"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex MerkleAssertRx = new(
        @"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Monacoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Monacoin
            && string.Equals(spec.Algorithm, "lyra2rev2", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (lyra2rev2, daemon-mined)"));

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
            // GenesisH0 throws this when no genesis asserts are found (wrong base / already patched).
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
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisPubKey, spec.Identity.GenesisPubKeyHex);

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network identity for the three networks with literal pchMessageStart bytes
        //    (SigNet derives its magic from the signet challenge, so it is left untouched).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0xfb, 0xc0, 0xb6, 0xdb], origPort: 9401,
            origBech32: "mona", origFixedSeeds: "chainparams_seed_main",
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xfd, 0xd2, 0xc8, 0xf1], origPort: 19403,
            origBech32: "tmona", origFixedSeeds: "chainparams_seed_test",
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 20444,
            origBech32: "rmona", origFixedSeeds: null,
            spec.Economics, spec.Difficulty);

        // 3. Genesis: let the daemon mine its own genesis (SHA-256d GetHash) for EVERY network,
        //    including SigNet which shares the global helper. Every canonical `uint256S("0x...")`
        //    genesis-hash assert becomes the self-mining loop; every merkle assert is dropped.
        c = EnsureMiningIncludes(c);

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
        string origBech32, string? origFixedSeeds,
        EconomicsSpec? economics, DifficultySpec? difficulty)
    {
        // powLimit = target(nBits) so the genesis the daemon mines satisfies the chain's PoW limit.
        // Monacoin uses the old uint256S("...") form (no 0x prefix on powLimit).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"consensus\.powLimit\s*=\s*uint256S\(""[0-9a-fA-F]+""\);",
            $"consensus.powLimit = uint256S(\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\");");

        // Genesis call: apply recipe nTime/nBits/reward, preserve nVersion (1) and zero the nonce
        // (the self-mining loop increments it). Anchor on a real (non-commented) genesis line and
        // capture the leading "genesis = CreateGenesisBlock(" + the nVersion arg so they carry over.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"(?m)^([ \t]*genesis = CreateGenesisBlock\()\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*(\d+),\s*[^;]*;",
            $"${{1}}{net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.ParseNBits().ToString(CultureInfo.InvariantCulture)}, ${{2}}, {reward.ToString(CultureInfo.InvariantCulture)});");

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

        // base58 prefixes. Monacoin writes `std::vector<unsigned char>(1,N)` (no space after the
        // comma); SECRET_KEY is alignment-padded before the '=', so the regex tolerates the spacing
        // and any trailing inline comment is left intact (only the value literal is replaced).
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

        // Seed nodes: when configured, drop the base's compiled fixed seeds AND DNS seeds, add the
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
        if (economics?.BlockTargetSpacingSeconds is { } spacing)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nPowTargetSpacing\s*=\s*[^;]+;",
                $"consensus.nPowTargetSpacing = {spacing.ToString(CultureInfo.InvariantCulture)};");
        }

        if (economics?.SubsidyHalvingIntervalBlocks is { } halvingInterval)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nSubsidyHalvingInterval\s*=\s*\d+;",
                $"consensus.nSubsidyHalvingInterval = {halvingInterval.ToString(CultureInfo.InvariantCulture)};");
        }

        // --- Optional difficulty knobs ---
        if (difficulty?.PowTargetTimespanSeconds is { } timespan)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nPowTargetTimespan\s*=\s*[^;]+;",
                $"consensus.nPowTargetTimespan = {timespan.ToString(CultureInfo.InvariantCulture)};");
        }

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

        // Monacoin's CreateBaseChainParams uses the 3-arg form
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
    /// entry, leaving the onion port untouched. Tolerant: a missing label is a no-op so only the
    /// entries that exist are repointed.
    /// </summary>
    private static string PatchRpcPort(string c, string label, int rpcPort)
    {
        string pattern =
            $"(?<lead>CBaseChainParams>\\(\"{System.Text.RegularExpressions.Regex.Escape(label)}\", )\\d+(?<tail>, \\d+\\))";
        var rx = new System.Text.RegularExpressions.Regex(
            pattern, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5));
        return rx.IsMatch(c)
            ? rx.Replace(c, m => m.Groups["lead"].Value + rpcPort.ToString(CultureInfo.InvariantCulture) + m.Groups["tail"].Value)
            : c;
    }

    /// <summary>
    /// Renames the daemon/cli/tx triple from <c>monacoind</c>/<c>monacoin-cli</c>/<c>monacoin-tx</c>
    /// to the coin's branding in the autotools <c>src/Makefile.am</c>. Automake derives a program's
    /// build inputs from variables whose name is the program name with non-alphanumerics turned into
    /// <c>_</c> (e.g. <c>monacoind_SOURCES</c>, <c>monacoin_cli_LDADD</c>), so renaming the
    /// <c>bin_PROGRAMS</c> entries alone is not enough — BOTH the entries AND every line-leading
    /// per-program variable are renamed. The build then emits <c>{binaryName}d</c> as the daemon
    /// target. (Inlined from the MakefileProgramRenamer model; this project does not reference Common.)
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
        m = RenameMakefile(m, "monacoin", b.BinaryName);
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
    /// Ensures the headers the self-mining loop needs are included: <c>&lt;cstdio&gt;</c> for
    /// <c>fprintf</c> and <c>&lt;arith_uint256.h&gt;</c> for <c>arith_uint256</c>/<c>UintToArith256</c>.
    /// Monacoin's <c>src/kernel/chainparams.cpp</c> includes neither (it works in target arithmetic via
    /// <c>uint256</c> only), so both are injected after the <c>&lt;kernel/chainparams.h&gt;</c> header.
    /// </summary>
    private static string EnsureMiningIncludes(string c)
    {
        var needed = new List<string>(2);
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            needed.Add("#include <cstdio>");
        }

        if (!c.Contains("#include <arith_uint256.h>", StringComparison.Ordinal))
        {
            needed.Add("#include <arith_uint256.h>");
        }

        if (needed.Count == 0)
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include <kernel/chainparams.h>",
            "#include <kernel/chainparams.h>\n" + string.Join("\n", needed));
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "lyra2rev2",
            ["note"] = "Genesis is mined by the daemon on first start (compile-and-mine self-mining loop). "
                + "CBlockHeader::GetHash() is SHA-256d (block identity); Lyra2REv2 is a separate GetPoWHash() "
                + "that the genesis is never PoW-checked against at startup. Read the GENESISMINE line from "
                + "stderr and pin the printed hash for production checkpoints.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "lyra2rev2",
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
        sb.Append("Generated by CoinCreators from Monacoin ").Append(spec.BaseVersion)
            .Append(" — Proof of Work, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (Lyra2REv2 `GetPoWHash()` cannot be mined in C#).");
        sb.AppendLine("`CBlockHeader::GetHash()` is SHA-256d (block identity), which is what the genesis assert checks;");
        sb.AppendLine("the genesis is not PoW-checked at startup. On first start each network prints a `GENESISMINE`");
        sb.AppendLine("line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Monacoin is a Bitcoin Core 25 autotools tree with FOUR networks");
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
