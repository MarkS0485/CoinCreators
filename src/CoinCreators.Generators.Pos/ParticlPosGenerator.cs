using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Generators.Common;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pos;

/// <summary>
/// Generates a Particl (v27.2.x, Bitcoin Core 26 lineage, autotools) Proof-of-Stake clone. Particl
/// is a privacy chain (Confidential Transactions / RingCT, all inherited) whose <b>genesis block is a
/// PoW block</b> mined under SHA-256d: <c>CBlockHeader::GetHash()</c> is plain SHA-256d
/// (<c>HashWriter &lt;&lt; header</c>), and at height 0 the chain is not yet in PoS, so the genesis is
/// validated by <c>CheckProofOfWork(genesis.GetHash(), nBits, ...)</c> at startup. There is no exotic
/// PoW (no scrypt/X11), so the Monacoin/GenesisH0 <b>compile-and-mine</b> technique applies cleanly:
/// every genesis-hash assert in <c>src/kernel/chainparams.cpp</c> becomes a self-mining loop so the
/// daemon mines its own SHA-256d genesis on first start.
/// </summary>
/// <remarks>
/// <para>
/// Particl's chainparams differ from a stock Core-26 tree in three ways the generator must handle:
/// </para>
/// <list type="number">
/// <item>The genesis is built by dedicated Particl helpers
/// (<c>particl::CreateGenesisBlockMainNet/TestNet/RegTest(nTime, nNonce, nBits)</c>) that embed the
/// chain's confidential-output structure — the recipe nNonce is zeroed and the loop searches it.</item>
/// <item>Particl blocks carry an extra <c>hashWitnessMerkleRoot</c>, so each network asserts THREE
/// genesis values (<c>hashGenesisBlock</c>, <c>hashMerkleRoot</c>, <c>hashWitnessMerkleRoot</c>); the
/// merkle and witness-merkle asserts are dropped (they are recomputed by the builder), the
/// genesis-hash assert is replaced by the mining loop.</item>
/// <item>SigNet (a fourth network) keeps its base identity and derives its magic from the signet
/// challenge, but shares the global genesis helper — so the whole-file assert sweep converts its
/// genesis assert too and no network's startup assert can fail.</item>
/// </list>
/// <para>
/// PoS activation needs no special handling for reaching genesis: at height 0 the chain is always a
/// PoW block (the regtest/testnet/mainnet startup path runs <c>CheckProofOfWork</c>, not
/// <c>CheckProofOfStake</c>, for the genesis), so a mined SHA-256d genesis under the network's
/// <c>powLimit</c> is accepted with no stake. <c>powLimit</c> is set to <c>target(nBits)</c> per
/// network so the mined genesis passes the range + work checks. Genesis constants are emitted by the
/// daemon on the box (GENESISMINE on stderr); no managed constants are produced.
/// </para>
/// </remarks>
public sealed class ParticlPosGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/kernel/chainparams.cpp";
    private const string ChainParamsBaseRel = "src/chainparamsbase.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // The shared 7-arg genesis-helper literals (one global edit each). pszTimestamp is the generic
    // Bitcoin coinbase used by the fallback CreateGenesisBlock(); the genesis output pubkey is the
    // standard secp256k1 point used by that helper. (The Particl mainnet/testnet builders carry their
    // own coinbase text and outputs, which we leave intact — the recipe identity reaches the chain via
    // the patched per-network genesis call, magic, ports, powLimit and address prefixes below.)
    private const string OrigPszTimestamp =
        "\"The Times 03/Jan/2009 Chancellor on brink of second bailout for banks\"";

    // The C++ self-mining loop replacing a genesis-hash assert. References only `genesis`/`consensus`,
    // present in every chainparams network scope. It spins the nonce until the block's own SHA-256d
    // GetHash() meets the compact target (genesis.nBits), prints a GENESISMINE line, and pins the hash.
    // Particl blocks also carry hashWitnessMerkleRoot; the builders recompute both merkle roots, so the
    // loop only needs to pin the block hash after the nonce search.
    private const string MiningLoop =
        "{ arith_uint256 bnGenTarget; bool fNeg, fOver; bnGenTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetHash()) > bnGenTarget) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s witmerkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str(), genesis.hashWitnessMerkleRoot.ToString().c_str()); "
        + "consensus.hashGenesisBlock = genesis.GetHash(); }";

    // Core-26 uint256S("0x...") assert forms used by Particl. The genesis-hash assert becomes the
    // mining loop; the merkle and witness-merkle asserts are dropped (recomputed by the builder).
    private static readonly Regex GenesisHashAssertRx = new(
        @"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex MerkleAssertRx = new(
        @"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex WitnessMerkleAssertRx = new(
        @"assert\(genesis\.hashWitnessMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    public CoinFamily Family => CoinFamily.Pos;

    public BaseChain Base => BaseChain.Particl;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Particl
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; SHA-256d genesis self-mining injected (compile-and-mine)"));

            PatchChainParamsBase(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsBaseRel, "RPC ports patched"));

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (sha256d, daemon-mined)"));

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
    }

    private static void PatchChainParams(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // 1. Shared fallback-helper coinbase text (global, exactly once). The output pubkey of the
        //    fallback helper is not a unique literal worth re-pointing for the privacy networks, whose
        //    real outputs live in the Particl builders; the recipe identity reaches the chain via the
        //    per-network identity fields below. The coinbase appears twice in the regtest/testnet
        //    builders too, so we re-point it everywhere it occurs as the coin's coinbase message.
        c = ReplaceAllCoinbaseText(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network identity for the three networks with literal pchMessageStart bytes and a
        //    `particl::CreateGenesisBlock<Net>(...)` genesis call. (SigNet derives its magic from the
        //    signet challenge and keeps its base genesis, so it is left untouched apart from the global
        //    assert sweep below.)
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward, "MainNet",
            origMagic: [0xfb, 0xf2, 0xef, 0xb4], origPort: 51738,
            origBech32: "pw", origPowLimit: "000000000000bfffffffffffffffffffffffffffffffffffffffffffffffffff",
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward, "TestNet",
            origMagic: [0x08, 0x11, 0x05, 0x0b], origPort: 51938,
            origBech32: "tpw", origPowLimit: "000000000005ffffffffffffffffffffffffffffffffffffffffffffffffffff",
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward, "RegTest",
            origMagic: [0x09, 0x12, 0x06, 0x0c], origPort: 11938,
            origBech32: "rtpw", origPowLimit: "7fffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
            spec.Economics, spec.Difficulty);

        // 3. Genesis: let the daemon mine its own genesis (SHA-256d GetHash) for EVERY network,
        //    including SigNet which shares the fallback helper. Every `uint256S("0x...")` genesis-hash
        //    assert becomes the self-mining loop; every (witness-)merkle assert is dropped.
        c = EnsureMiningIncludes(c);

        int injected = GenesisHashAssertRx.Count(c);
        if (injected == 0)
        {
            throw new PatchAnchorException(
                "no `assert(consensus.hashGenesisBlock == uint256S(\"0x...\"))` found — wrong base or already patched.");
        }

        c = GenesisHashAssertRx.Replace(c, _ => MiningLoop);
        c = MerkleAssertRx.Replace(c, _ => "/* merkle assert removed for mining */");
        c = WitnessMerkleAssertRx.Replace(c, _ => "/* witness merkle assert removed for mining */");

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward, string builderSuffix,
        byte[] origMagic, int origPort,
        string origBech32, string origPowLimit,
        EconomicsSpec? economics, DifficultySpec? difficulty)
    {
        // powLimit = target(nBits) so the genesis the daemon mines satisfies CheckProofOfWork's range
        // and work checks at startup. Particl uses the old uint256S("...") form (no 0x prefix).
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"consensus.powLimit = uint256S(\"{origPowLimit}\");",
            $"consensus.powLimit = uint256S(\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\");");

        // Genesis call: apply recipe nTime/nBits, zero the nonce (the self-mining loop increments it).
        // The Particl builders take (nTime, nNonce, nBits) and embed reward/outputs internally, so no
        // reward arg is threaded here. Anchored on the network-specific builder name so it is unique.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            $@"genesis = particl::CreateGenesisBlock{builderSuffix}\(\d+,\s*\d+,\s*0x[0-9a-fA-F]+\);[^\n]*",
            $"genesis = particl::CreateGenesisBlock{builderSuffix}({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.ParseNBits().ToString(CultureInfo.InvariantCulture)});");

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

        // base58 prefixes. Particl writes the brace-init form `base58Prefixes[X] = {0xNN};` (single
        // byte). Only the value byte is replaced; any trailing inline comment is left intact.
        c = ReplaceBase58Brace(c, region, "PUBKEY_ADDRESS", net.PubkeyAddressPrefix);
        c = ReplaceBase58Brace(c, region, "SCRIPT_ADDRESS", net.ScriptAddressPrefix);
        c = ReplaceBase58Brace(c, region, "SECRET_KEY", net.SecretKeyPrefix);

        // bech32 HRP (the chain's primary segwit-style HRP).
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"bech32_hrp = \"{origBech32}\";", $"bech32_hrp = \"{net.Bech32Hrp}\";");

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

    /// <summary>
    /// Replaces a single-byte Particl base58 prefix written in the brace-init form
    /// <c>base58Prefixes[NAME] = {0xNN};</c> (with arbitrary alignment whitespace and an optional
    /// trailing comment). Only the value byte is rewritten.
    /// </summary>
    private static string ReplaceBase58Brace(string c, string region, string name, int value)
    {
        return PatchSetEngine.ReplaceInRegionRegex(c, region,
            $@"base58Prefixes\[{name}\]\s*=\s*\{{0x[0-9a-fA-F]+\}};",
            $"base58Prefixes[{name}] = {{0x{value:x2}}};");
    }

    /// <summary>
    /// Re-points every occurrence of the fallback genesis coinbase string to the coin's pszTimestamp.
    /// The literal appears in the regtest and testnet builders and in the fallback
    /// <c>CreateGenesisBlock()</c> overload; all are the coin's coinbase message and are re-pointed
    /// together. (Mainnet's builder uses its own BTC-anchored coinbase, which is left intact.)
    /// </summary>
    private static string ReplaceAllCoinbaseText(string c, string target, string replacement)
    {
        if (!c.Contains(target, StringComparison.Ordinal))
        {
            throw new PatchAnchorException(
                $"expected the fallback genesis coinbase literal in src/kernel/chainparams.cpp");
        }

        return c.Replace(target, replacement, StringComparison.Ordinal);
    }

    private static void PatchChainParamsBase(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsBaseRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string c = File.ReadAllText(path);

        // Particl's CreateBaseChainParams uses the 3-arg form
        // make_unique<CBaseChainParams>("<label>", <rpcPort>, <onionPort>); only the RPC (middle) port
        // is repointed, the onion port is preserved. Labels: main "" / testnet "testnet" / regtest
        // "regtest" (the signet entry keeps its base ports).
        c = PatchRpcPort(c, "", spec.Networks["main"].RpcPort);
        c = PatchRpcPort(c, "testnet", spec.Networks["testnet"].RpcPort);
        c = PatchRpcPort(c, "regtest", spec.Networks["regtest"].RpcPort);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Replaces the RPC (middle) port in a 3-arg
    /// <c>make_unique&lt;CBaseChainParams&gt;("&lt;label&gt;", &lt;rpcPort&gt;, &lt;onionPort&gt;)</c>
    /// entry, leaving the onion port untouched. The empty-label (mainnet) entry is matched without
    /// colliding with the longer labels because the label is quoted exactly.
    /// </summary>
    private static string PatchRpcPort(string c, string label, int rpcPort)
    {
        string pattern =
            $"(?<lead>CBaseChainParams>\\(\"{Regex.Escape(label)}\",\\s*)\\d+(?<tail>,\\s*\\d+\\))";
        var rx = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(5));
        return rx.IsMatch(c)
            ? rx.Replace(c, m => m.Groups["lead"].Value + rpcPort.ToString(CultureInfo.InvariantCulture) + m.Groups["tail"].Value)
            : c;
    }

    /// <summary>
    /// Renames the daemon/cli/tx triple (<c>particld</c>/<c>particl-cli</c>/<c>particl-tx</c>) to the
    /// coin's branding in the autotools <c>src/Makefile.am</c>. The shared <c>particl_*</c> helper
    /// variables (<c>particl_daemon_sources</c>, <c>particl_bin_cppflags</c>, …) are NOT touched: the
    /// renamer is anchored on the exact program prefixes <c>particld_</c>/<c>particl_cli_</c>/
    /// <c>particl_tx_</c>, which do not match the shorter <c>particl_</c> helper prefix. The wallet/
    /// util/node/chainstate programs are likewise left under their own prefixes.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileRel.Replace('/', Path.DirectorySeparatorChar));
        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "particl", b.BinaryName);
        File.WriteAllText(path, m);
    }

    /// <summary>
    /// Ensures the headers the self-mining loop needs are included: <c>&lt;cstdio&gt;</c> for
    /// <c>fprintf</c> and <c>&lt;arith_uint256.h&gt;</c> for <c>arith_uint256</c>/<c>UintToArith256</c>.
    /// Particl's <c>src/kernel/chainparams.cpp</c> includes neither, so both are injected after the
    /// <c>&lt;kernel/chainparams.h&gt;</c> header.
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
            ["algorithm"] = "sha256d",
            ["note"] = "Genesis is mined by the daemon on first start (compile-and-mine self-mining loop). "
                + "Particl's CBlockHeader::GetHash() is SHA-256d (HashWriter), and the genesis (height 0) "
                + "is a PoW block validated by CheckProofOfWork at startup, before PoS activates. Read the "
                + "GENESISMINE line from stderr and pin the printed hash for production checkpoints.",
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
        sb.Append("Generated by CoinCreators from Particl ").Append(spec.BaseVersion)
            .Append(" — Proof of Stake (Bitcoin Core 26 lineage), genesis PoW algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (compile-and-mine self-mining loop).");
        sb.AppendLine("`CBlockHeader::GetHash()` is SHA-256d (block identity); at height 0 the chain is a");
        sb.AppendLine("PoW block validated by `CheckProofOfWork` at startup, before PoS activates, so a mined");
        sb.AppendLine("SHA-256d genesis under the network's `powLimit` is accepted. On first start each network");
        sb.AppendLine("prints a `GENESISMINE` line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Particl is an autotools Bitcoin-Core-26 privacy tree (Confidential Transactions / RingCT,");
        sb.AppendLine("inherited) with FOUR networks (main/testnet/signet/regtest); only main/testnet/regtest are");
        sb.AppendLine("re-identified. The genesis is built by Particl's `CreateGenesisBlock<Net>` helpers.");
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
