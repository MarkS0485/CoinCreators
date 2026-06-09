using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoinCreators.Core;
using CoinCreators.Genesis;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Feathercoin clone. Feathercoin is a Bitcoin-Core-0.20/0.21-lineage autotools chain whose
/// chain parameters live in <c>src/chainparams.cpp</c> and whose binaries
/// (<c>feathercoind</c>/<c>feathercoin-cli</c>/<c>feathercoin-tx</c>) are named in
/// <c>src/Makefile.am</c>. The PoW is <b>NeoScrypt</b> (profile-selected per block time), which cannot
/// be mined in managed C#, so the genesis is <b>compile-and-mine</b>: every genesis-hash assert in
/// <c>chainparams.cpp</c> is rewritten into a loop that grinds the nonce until the block's own NeoScrypt
/// PoW hash meets the target, prints the result, and re-pins <c>consensus.hashGenesisBlock</c> — i.e. the
/// daemon mines its own genesis on first start. Base commit
/// <c>d091d80b8b8eb0ac8cf9f8915b85d5b2eaf2aaca</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The grind must use the NeoScrypt hash, not SHA-256d.</b> Like Litecoin (and unlike Monacoin),
/// Feathercoin <i>does</i> PoW-check its genesis at startup: <c>CheckBlockHeader</c> /
/// <c>ReadBlockFromDisk</c> call
/// <c>CheckProofOfWork(GetBlockProofOfWorkHash(block, consensus), block.nBits, consensus)</c>, where
/// <c>GetBlockProofOfWorkHash</c> = <c>block.GetPoWHash(profile)</c> = the NeoScrypt hash. The block
/// <i>identity</i> hash (<c>genesis.GetHash()</c>, what <c>hashGenesisBlock</c> asserts) is still
/// SHA-256d. So the genesis nonce must be ground until the <b>NeoScrypt</b> hash meets the target, then
/// <c>consensus.hashGenesisBlock</c> is pinned to the SHA-256d <c>GetHash()</c> — otherwise the daemon
/// rejects its own genesis with "high-hash" / "proof of work failed". The injected loop therefore
/// grinds until <c>UintToArith256(genesis.GetPoWHash(profile))</c> ≤ target — the same NeoScrypt hash
/// the daemon checks.
/// </para>
/// <para>
/// The NeoScrypt profile is reproduced inline from <c>GetProofOfWorkProfile</c>: NeoScrypt (0x0) when
/// the block time is at/after <c>consensus.nNeoScryptFork</c>, the legacy scrypt-compat profile (0x3)
/// before it. The loop calls <c>genesis.GetPoWHash(profile)</c> directly (in
/// <c>primitives/block.cpp</c> / libbitcoin_consensus) rather than the <c>pow.cpp</c> dispatcher
/// <c>GetBlockProofOfWorkHash</c> — chainparams.cpp links into libbitcoin_common, which the non-server
/// tools (<c>feathercoin-tx</c>) link without libbitcoin_server, so referencing the dispatcher there is
/// an undefined-symbol link error.
/// </para>
/// <para>
/// <b>Four networks.</b> The tree defines <c>CMainParams</c>, <c>CTestNetParams</c>,
/// <c>SigNetParams</c>, <c>CRegTestParams</c>. The recipe supplies the three canonical networks; SigNet
/// derives its magic from the signet challenge via <c>memcpy</c> (no literal to patch) and keeps its
/// base identity, but its genesis assert is converted by the whole-file mining-loop sweep too, so no
/// network's startup assert can fail. main/testnet/regtest all build their genesis via
/// <c>CreateFeathercoinGenesisBlock(nTime, nNonce, nBits, nVersion, reward)</c> — nBits is the THIRD
/// argument; SigNet uses <c>CreateFeathercoinSignetGenesisBlock</c>.
/// </para>
/// <para>
/// <b>Genesis coinbase identity.</b> The recipe's pszTimestamp and output pubkey replace those of the
/// <i>Feathercoin</i> genesis helper (the "Steve Jobs" coinbase / <c>040184710f…</c> pubkey used by
/// main/testnet/regtest). The pubkey literal also appears in the SigNet helper; both occurrences are
/// repointed to the recipe pubkey (harmless — SigNet is not a target network and self-mines its
/// genesis). powLimit is set to <c>target(nBits)</c> per network so the daemon-mined genesis satisfies
/// the chain's PoW limit range check.
/// </para>
/// </remarks>
public sealed class FeathercoinPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // The "Steve Jobs" coinbase of the Feathercoin genesis helper (CreateFeathercoinGenesisBlock),
    // matched by regex so the UTF-8 right-single-quote in "Apple’s" need not be embedded here. Occurs
    // exactly once (the SigNet helper uses a different "…Feathercoin signet launches" string, and the
    // unused Bitcoin helper uses "The Times 03/Jan/2009 …").
    private static readonly Regex FeathercoinPszTimestampRx = new(
        @"""NY Times 05/Oct/2011 Steve Jobs,[^""]*""",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    // The genesis output pubkey of the Feathercoin (and SigNet) helper. Appears TWICE; both are
    // repointed to the recipe pubkey.
    private const string OrigGenesisPubKey =
        "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9";

    // NeoScrypt genesis self-mining loop replacing a genesis-hash assert. References only
    // `genesis`/`consensus`, both in scope in every chainparams network constructor. It grinds nNonce
    // until the block's own NeoScrypt PoW hash meets the compact target, then pins the SHA-256d header
    // hash as hashGenesisBlock. A function-local static cache keyed by (nBits,nTime) memoises the first
    // mine: Feathercoin builds each CChainParams several times per process (SelectParams + arg parsing),
    // and this re-uses the first result instead of re-grinding/re-printing.
    //
    // It calls genesis.GetPoWHash(profile) DIRECTLY (defined in primitives/block.cpp, in
    // libbitcoin_consensus) rather than the pow.cpp dispatcher GetBlockProofOfWorkHash(): chainparams.cpp
    // compiles into libbitcoin_common, which the non-server tools (feathercoin-tx) link WITHOUT
    // libbitcoin_server/pow.cpp — so referencing GetBlockProofOfWorkHash there is an undefined-symbol
    // link error. The profile is reproduced inline from GetProofOfWorkProfile: NeoScrypt (0x0) at/after
    // nNeoScryptFork, the legacy scrypt-compat profile (0x3) before it — the same hash CheckProofOfWork
    // uses at startup, so the mined block passes the daemon's own PoW check.
    private const string MiningLoop =
        "{ static std::map<std::pair<uint32_t,uint32_t>,std::pair<uint32_t,uint256>> ccCache; "
        + "auto ccKey = std::make_pair(genesis.nBits, genesis.nTime); auto ccIt = ccCache.find(ccKey); "
        + "if (ccIt != ccCache.end()) { genesis.nNonce = ccIt->second.first; consensus.hashGenesisBlock = ccIt->second.second; } "
        + "else { unsigned int ccProfile = (genesis.GetBlockTime() >= consensus.nNeoScryptFork) ? 0x0u : 0x3u; "
        + "arith_uint256 ccTarget; bool ccNeg, ccOver; ccTarget.SetCompact(genesis.nBits, &ccNeg, &ccOver); "
        + "while (UintToArith256(genesis.GetPoWHash(ccProfile)) > ccTarget) { ++genesis.nNonce; } "
        + "consensus.hashGenesisBlock = genesis.GetHash(); "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u powhash=%s hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetPoWHash(ccProfile).ToString().c_str(), "
        + "genesis.GetHash().ToString().c_str(), genesis.hashMerkleRoot.ToString().c_str()); "
        + "ccCache[ccKey] = std::make_pair(genesis.nNonce, consensus.hashGenesisBlock); } }";

    // Old uint256S("0x...") assert form (Bitcoin Core 0.20/0.21 lineage), for all four networks.
    private static readonly Regex GenesisHashAssertRx = new(
        @"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex MerkleAssertRx = new(
        @"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Feathercoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Feathercoin
            && string.Equals(spec.Algorithm, "neoscrypt", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; NeoScrypt genesis self-mining injected (compile-and-mine)"));

            PatchBinaryNames(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (neoscrypt, daemon-mined)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box (NeoScrypt), not in C#: no constants to return.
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

        // 1. Genesis-coinbase identity of the Feathercoin helper: pszTimestamp (unique, regex) and the
        //    output pubkey (appears twice — Feathercoin + SigNet helpers; both repointed).
        int tsCount = FeathercoinPszTimestampRx.Count(c);
        if (tsCount != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one Feathercoin genesis pszTimestamp, found {tsCount} — wrong base or drift.");
        }

        c = FeathercoinPszTimestampRx.Replace(c, _ => CppString(spec.Identity.PszTimestamp));
        c = ReplaceAllExpectAtLeastOne(c, OrigGenesisPubKey, spec.Identity.GenesisPubKeyHex);

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network identity. CreateFeathercoinGenesisBlock signature: (nTime, nNonce, nBits,
        //    nVersion, reward). Magic literals exist for main/testnet/regtest (SigNet derives via memcpy).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0x41, 0x15, 0x1a, 0x21], origPort: 9336,
            origBech32: "fc", origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0x91, 0x65, 0x6a, 0x71], origPort: 19336,
            origBech32: "tf", origFixedSeeds: "pnSeed6_test");

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xd1, 0xa5, 0xaa, 0xb1], origPort: 18446,
            origBech32: "fcrt", origFixedSeeds: null);

        // 3. Ensure the headers the mining loop needs: <arith_uint256.h> for
        //    arith_uint256/UintToArith256, <cstdio> for fprintf, <map>/<utility> for the static cache.
        //    genesis.GetPoWHash is declared in <primitives/block.h>, already included transitively via
        //    <chainparams.h>. (Deliberately NOT <pow.h>: GetBlockProofOfWorkHash lives in
        //    libbitcoin_server, which the non-server tools do not link.)
        c = EnsureInclude(c, "<arith_uint256.h>");
        c = EnsureInclude(c, "<cstdio>");
        c = EnsureInclude(c, "<map>");
        c = EnsureInclude(c, "<utility>");

        // 4. Genesis: rewrite every hashGenesisBlock assert into the NeoScrypt mining loop (all four
        //    networks, SigNet included) and drop every merkle assert (the daemon-mined block carries the
        //    genuine merkle root). Fail loud if the canonical assert form is not found (wrong base).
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
        byte[] origMagic, int origPort, string origBech32, string? origFixedSeeds)
    {
        // powLimit = target(nBits) so the daemon-mined genesis satisfies the chain's PoW limit. The
        // Feathercoin tree uses the old uint256S("...") form (no 0x prefix).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"consensus\.powLimit\s*=\s*uint256S\(""[0-9a-fA-F]+""\);",
            $"consensus.powLimit = uint256S(\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\");");

        // Genesis call: apply recipe nTime/nBits/reward, reset nNonce to 0 (the loop grinds it), preserve
        // nVersion. Signature: CreateFeathercoinGenesisBlock(nTime, nNonce, nBits, nVersion, reward).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"genesis = CreateFeathercoinGenesisBlock\(\d+,\s*\d+,\s*0x[0-9a-fA-F]+,\s*(\d+),\s*[^;]*;",
            $"genesis = CreateFeathercoinGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.ParseNBits().ToString(CultureInfo.InvariantCulture)}, $1, {reward.ToString(CultureInfo.InvariantCulture)});");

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

        // base58 prefixes. Feathercoin writes `std::vector<unsigned char>(1,N)` (no space after comma);
        // SECRET_KEY is alignment-padded before the '=', so the regex tolerates whitespace.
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

        // Seed nodes: when configured, drop the base's compiled fixed seeds + DNS seeds and add the
        // configured ones. regtest has no fixed-seeds anchor (origFixedSeeds null), so this only fires
        // on main/testnet, and only when the recipe supplies seedNodes (the MVP supplies none).
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            var sb = new StringBuilder("vFixedSeeds.clear();\n        vSeeds.clear();");
            foreach (string seed in net.Seeds)
            {
                sb.Append("\n        vSeeds.emplace_back(\"").Append(seed).Append("\");");
            }

            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                sb.ToString());
        }

        return c;
    }

    /// <summary>
    /// Renames the daemon/cli/tx triple from <c>feathercoind</c>/<c>feathercoin-cli</c>/<c>feathercoin-tx</c>
    /// to the coin's branding in the autotools <c>src/Makefile.am</c>. In automake a program's build
    /// inputs come from variables named after the program (non-alphanumerics → <c>_</c>), so BOTH the
    /// <c>bin_PROGRAMS</c> entries AND every line-leading per-program variable are renamed; RHS source
    /// filenames are left untouched so no files move on disk. Feathercoin's other programs
    /// (<c>feathercoin-node</c>/<c>feathercoin-wallet</c>) have different prefixes and are left alone.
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
        m = RenameMakefile(m, "feathercoin", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));
    }

    private static string RenameMakefile(string makefile, string oldBase, string newBinaryName)
    {
        string m = RenameProgramEntry(makefile, oldBase + "d", newBinaryName + "d");
        m = RenameProgramEntry(m, oldBase + "-cli", newBinaryName + "-cli");
        m = RenameProgramEntry(m, oldBase + "-tx", newBinaryName + "-tx");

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
    /// Replaces every occurrence of <paramref name="target"/> with <paramref name="replacement"/>,
    /// throwing if it never appears (fail-loud on base drift).
    /// </summary>
    private static string ReplaceAllExpectAtLeastOne(string content, string target, string replacement)
    {
        if (!content.Contains(target, StringComparison.Ordinal))
        {
            throw new PatchAnchorException(
                $"expected at least one occurrence of anchor [{(target.Length <= 40 ? target : target[..37] + "...")}] in file, found 0");
        }

        return content.Replace(target, replacement, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures an angle-bracket include is present, inserting it right after
    /// <c>#include &lt;chainparams.h&gt;</c> (which Feathercoin's chainparams.cpp always has). No-op when
    /// already present.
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
            ["algorithm"] = "neoscrypt",
            ["note"] = "Genesis is mined by the daemon on first start (NeoScrypt PoW self-mining loop). "
                + "Feathercoin PoW-checks its genesis at startup, so the nonce is ground until the NeoScrypt "
                + "hash (GetBlockProofOfWorkHash) meets the target; consensus.hashGenesisBlock is then the "
                + "SHA-256d header hash (genesis.GetHash()). Read the GENESISMINE line from stderr and pin "
                + "the printed hashes for production checkpoints.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "neoscrypt",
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
        sb.Append("Generated by CoinCreators from Feathercoin ").Append(spec.BaseVersion)
            .Append(" — NeoScrypt proof-of-work, algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on first start** (NeoScrypt cannot be mined in C#).");
        sb.AppendLine("Feathercoin PoW-checks its genesis at startup, so the nonce is ground against the");
        sb.AppendLine("NeoScrypt hash (`GetBlockProofOfWorkHash`); `consensus.hashGenesisBlock` is then the");
        sb.AppendLine("SHA-256d header hash (`genesis.GetHash()`). On first start each network prints a");
        sb.AppendLine("`GENESISMINE` line on stderr — pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Feathercoin is a Bitcoin-Core-0.20/0.21 autotools tree with FOUR networks");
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
