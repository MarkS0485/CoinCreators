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
/// Generates a Peercoin (PPC) clone — the first Proof-of-Stake coin (a PoW/PoS hybrid), built from
/// the Peercoin default branch (a Bitcoin-Core-23+-era autotools tree). Peercoin's genesis block is
/// a <b>SHA-256d Proof-of-Work block</b> (<c>nFlags == 0</c>), so — unlike PIVX (Quark) — the genesis
/// CAN be mined directly: <c>CBlockHeader::GetHash()</c> is plain SHA-256d (<c>SerializeHash</c>) and
/// the daemon DOES PoW-check the genesis at startup (<c>CheckBlockHeader → CheckProofOfWork(GetHash,
/// nBits)</c>). We therefore use the compile-and-mine technique (the same as Monacoin): the daemon
/// mines its own genesis on the build box by spinning the nonce until <c>GetHash() ≤ target(nBits)</c>,
/// which simultaneously satisfies the <c>hashGenesisBlock</c> assert and <c>CheckProofOfWork</c>.
/// </summary>
/// <remarks>
/// <para>
/// Peercoin specifics that differ from a vanilla Bitcoin clone:
/// <list type="bullet">
/// <item>The genesis builder is 6-arg —
/// <c>CreateGenesisBlock(nTimeTx, nTimeBlock, nNonce, nBits, nVersion, genesisReward)</c> — because
/// Peercoin transactions carry their own <c>nTime</c> (<c>txNew.nTime = nTimeTx</c>), which feeds the
/// merkle root. We apply the recipe's single nTime to BOTH time slots and zero the nonce (the mining
/// loop increments it); the merkle assert is dropped, so the changed tx-time is harmless.</item>
/// <item>The genesis output script is an empty <c>CScript()</c> with reward 0 — there is no genesis
/// output pubkey to patch, so <c>spec.Identity.GenesisPubKeyHex</c> is intentionally unused here.</item>
/// <item>powLimit is set to <c>target(nBits)</c> per network so the mined genesis always clears the
/// chain's PoW limit (the regtest base powLimit is already permissive).</item>
/// <item>The genesis is PoW (<c>nFlags == 0</c>), so reaching height 0 needs no staking; no PoS/mint
/// activation height has to be lowered for a fresh regtest chain to load genesis.</item>
/// </list>
/// </para>
/// <para>
/// Chainparams live in <c>src/kernel/chainparams.cpp</c> (FOUR networks: main/testnet/signet/regtest;
/// SigNet derives its magic from the signet challenge via <c>memcpy</c>, so it has no literal
/// <c>pchMessageStart</c> to patch). The whole-file mining-loop sweep converts SigNet's genesis assert
/// too, so SigNet's genesis <c>nBits</c> and <c>powLimit</c> are FIRST repointed to the recipe's easy
/// regtest target (<see cref="PatchSigNetGenesisEasy"/>) — otherwise the loop would inherit SigNet's
/// hard base target (e.g. <c>0x1d0fffff</c>) and spin forever, hanging the daemon at SigNet startup.
/// The build system is autotools, so binaries are rebranded
/// via <c>src/Makefile.am</c> program renaming (Monacoin/PIVX style), and RPC ports are repointed in
/// <c>src/chainparamsbase.cpp</c>.
/// </para>
/// </remarks>
public sealed class PeercoinPosGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/kernel/chainparams.cpp";
    private const string ChainParamsBaseRel = "src/chainparamsbase.cpp";
    private const string MakefileRel = "src/Makefile.am";
    private const string KernelRel = "src/kernel.cpp";

    // Shared 6-arg genesis-helper literal: the Peercoin coinbase message (one global edit).
    private const string OrigPszTimestamp =
        "\"Matonis 07-AUG-2012 Parallel Currencies And The Roadmap To Monetary Freedom\"";

    // Peercoin uses the old uint256S("0x...") assert form. The genesis-hash assert is rewritten into
    // a SHA-256d self-mining loop by GenesisH0; the merkle assert is dropped.

    public CoinFamily Family => CoinFamily.Pos;

    public BaseChain Base => BaseChain.Peercoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Peercoin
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

            PatchStakeModifierCheckpoints(context.OutputPath);
            files.Add(new GeneratedFile(KernelRel, "Peercoin height-0 stake-modifier checkpoint dropped (else the mined genesis is rejected by ConnectBlock)"));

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

        // 1. Shared genesis-helper literal: the coinbase message (global, exactly once). Peercoin's
        //    genesis output script is empty (CScript()), so there is no output pubkey hex to patch.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        // Peercoin's genesis coinbase reward MUST be 0. The genesis is a Proof-of-Work block, and
        // CheckBlock (validation.cpp) caps a PoW block's coinbase at GetProofOfWorkReward(nBits, time);
        // with the easy regtest target that ceiling is the minimum subsidy (~0.01–50 coins), so threading
        // the recipe's genesisRewardSatoshis (e.g. 5000 coins) into the genesis call makes the daemon
        // reject its own mined genesis with "bad-cb-amount, coinbase reward exceeded". The base genesis is
        // reward 0 on every network and its output script is an empty CScript() (nothing spendable), so we
        // keep the genesis reward at 0 — the recipe's reward governs ordinary block subsidy, not genesis.
        const long reward = 0;

        // 2. Per-network identity for the three networks with literal pchMessageStart bytes (SigNet
        //    derives its magic from the signet challenge via memcpy, so it is left untouched).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0xe6, 0xe8, 0xe9, 0xe5], origPort: 9901,
            origBech32: "pc", origFixedSeeds: "chainparams_seed_main",
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xcb, 0xf2, 0xc0, 0xef], origPort: 9903,
            origBech32: "tpc", origFixedSeeds: null,
            spec.Economics, spec.Difficulty);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xcb, 0xf2, 0xc0, 0xef], origPort: 9903,
            origBech32: "pcrt", origFixedSeeds: null,
            spec.Economics, spec.Difficulty);

        // 2b. SigNet is NOT a recipe network, so PatchNetwork never touches it — it keeps the base's
        //    HARD genesis nBits (0x1d0fffff) and a hard powLimit. But the global mining-loop sweep in
        //    step 3 below converts EVERY genesis assert into `while (GetHash() > target(nBits)) ++nNonce`,
        //    INCLUDING SigNet's. With SigNet's untouched 0x1d0fffff target, that loop searches a target
        //    ~16M× harder than regtest's, so it spins for an unbounded time and the daemon HANGS at
        //    startup (this was the bug: on SigNet construction the daemon never returns). SigNet is never
        //    selected by our flows, but the loop runs in the SigNetParams constructor whenever -signet is
        //    chosen. Repoint SigNet's genesis nBits AND powLimit to the same easy target the recipe
        //    networks use (regtest's nBits), so SigNet's mining loop terminates quickly and the mined
        //    genesis still clears CheckProofOfWork. This keeps -signet startable rather than hanging.
        PatchSigNetGenesisEasy(ref c, spec.Networks["regtest"].ParseNBits());

        // 3. Genesis: let the daemon mine its own SHA-256d genesis for EVERY network (all now have an
        //    easy target). Each `assert(consensus.hashGenesisBlock == uint256S(...))` becomes the
        //    self-mining loop; each merkle assert is dropped. GenesisH0 only injects <cstdio> when it
        //    sees `#include <chainparams.h>` (Peercoin uses the kernel/ path), and it does not add
        //    <arith_uint256.h>, so we ensure both headers ourselves below.
        c = EnsureMiningIncludes(c);
        (string text, int _) = GenesisH0.InjectMiningLoops(c);
        c = text;

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort,
        string origBech32, string? origFixedSeeds,
        EconomicsSpec? economics, DifficultySpec? difficulty)
    {
        // powLimit = target(nBits) so the genesis the daemon mines satisfies the chain's PoW limit.
        // Peercoin uses the old uint256S("...") form (no 0x prefix). CMainParams contains a SECOND,
        // commented-out (dead, Bitcoin-inherited) powLimit line inside a /* */ block, so anchoring on
        // powLimit alone matches twice. The LIVE powLimit is always immediately followed by the
        // `consensus.bnInitialHashTarget = uint256S(...)` line (Peercoin's PoS hash-target ceiling),
        // whereas the commented one is not — so we anchor on the powLimit+bnInitialHashTarget pair to
        // pin exactly the live assignment, and rewrite both to target(nBits) (bnInitialHashTarget must
        // be ≤ powLimit, so reusing the same value is safe and keeps the mined genesis valid).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"consensus\.powLimit\s*=\s*uint256S\(""[0-9a-fA-F]+""\);[^\n]*\n(?<pad>[ \t]*)consensus\.bnInitialHashTarget\s*=\s*uint256S\(""[0-9a-fA-F]+""\);[^\n]*",
            $"consensus.powLimit = uint256S(\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\");\n${{pad}}consensus.bnInitialHashTarget = uint256S(\"{PowLimitFormatter.ToUint256Hex(net.ParseNBits())}\");");

        // Genesis call: Peercoin's 6-arg form is CreateGenesisBlock(nTimeTx, nTimeBlock, nNonce, nBits,
        // nVersion, reward). Apply the recipe nTime to BOTH time slots, zero the nonce (the mining loop
        // increments it), set recipe nBits, preserve nVersion, set reward. Anchor captures the leading
        // "genesis = CreateGenesisBlock(" and the nVersion arg so they carry over.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"(?m)^([ \t]*genesis = CreateGenesisBlock\()\d+,\s*\d+,\s*\d+u?,\s*0x[0-9a-fA-F]+,\s*(\d+),\s*[^;]*;",
            $"${{1}}{net.NTime.ToString(CultureInfo.InvariantCulture)}, {net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.ParseNBits().ToString(CultureInfo.InvariantCulture)}, ${{2}}, {reward.ToString(CultureInfo.InvariantCulture)});");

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

        // base58 prefixes. Peercoin writes `std::vector<unsigned char>(1,N)` (no space after comma);
        // SECRET_KEY is alignment-padded before '=' and lines carry inline comments. The regex
        // tolerates the spacing and replaces only the value literal, leaving comments intact.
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

        // Seed nodes: when configured, drop the base's compiled fixed seeds AND DNS seeds, then add the
        // configured ones (Peercoin uses the single-arg emplace_back form). Only main passes a
        // fixed-seeds anchor; testnet/regtest already vFixedSeeds.clear(), so they are left untouched.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<uint8_t>(std::begin({origFixedSeeds}), std::end({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: false));
        }

        // --- Optional economics knobs (applied only when the recipe field is non-null) ---
        if (economics?.BlockTargetSpacingSeconds is { } spacing)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nStakeTargetSpacing\s*=\s*[^;]+;",
                $"consensus.nStakeTargetSpacing = {spacing.ToString(CultureInfo.InvariantCulture)};");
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

    /// <summary>
    /// Repoints the <c>SigNetParams</c> genesis to an easy target so the global mining-loop sweep
    /// terminates there instead of hanging. SigNet is not a recipe network (it has no literal
    /// <c>pchMessageStart</c> — its magic derives from the signet challenge), so <see cref="PatchNetwork"/>
    /// skips it and it keeps the base's HARD genesis <c>nBits</c> (e.g. <c>0x1d0fffff</c>). When step 3
    /// converts SigNet's genesis assert into <c>while (GetHash() &gt; target(nBits)) ++nNonce</c>, that
    /// hard target makes the loop run effectively forever, hanging the daemon at startup. We set both the
    /// genesis <c>nBits</c> and the SigNet <c>powLimit</c> to <paramref name="easyNBits"/> (the recipe's
    /// regtest target), so the loop finds a genesis in ~one nonce and the mined block clears
    /// <c>CheckProofOfWork</c>. The signet-magic <c>memcpy</c> derivation and challenge are left intact.
    /// </summary>
    private static void PatchSigNetGenesisEasy(ref string c, uint easyNBits)
    {
        const string Region = "class SigNetParams";

        // powLimit: SigNet has a single live `consensus.powLimit = uint256S("...")` with NO following
        // bnInitialHashTarget pair (unlike the class-based networks), so anchor on powLimit alone.
        c = PatchSetEngine.ReplaceInRegionRegex(c, Region,
            @"consensus\.powLimit\s*=\s*uint256S\(""[0-9a-fA-F]+""\);",
            $"consensus.powLimit = uint256S(\"{PowLimitFormatter.ToUint256Hex(easyNBits)}\");");

        // Genesis call: rewrite only the nBits arg (4th of the 6-arg Peercoin form) to the easy target,
        // preserving nTimeTx/nTimeBlock/nNonce/nVersion/reward — the merkle assert is dropped by the
        // mining sweep, so SigNet's changed coinbase message is harmless. The nonce stays as-is; the
        // injected loop increments it from there until the (now-easy) target is met.
        c = PatchSetEngine.ReplaceInRegionRegex(c, Region,
            @"(?m)^([ \t]*genesis = CreateGenesisBlock\(\d+,\s*\d+,\s*\d+u?,\s*)0x[0-9a-fA-F]+(,\s*\d+,\s*[^;]*;)",
            $"${{1}}{easyNBits.ToString(CultureInfo.InvariantCulture)}${{2}}");
    }

    /// <summary>
    /// Drops Peercoin's height-0 stake-modifier hard checkpoint so the mined genesis is accepted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Peercoin pins deterministic stake-modifier checksums per height in two maps in
    /// <c>src/kernel.cpp</c> (<c>mapStakeModifierCheckpoints</c> for main/regtest,
    /// <c>mapStakeModifierTestnetCheckpoints</c> for testnet), each opening with
    /// <c>( 0, 0x0e00670bu )</c> — the checksum of <i>Peercoin's own</i> genesis. At startup
    /// <c>ConnectBlock</c> calls <c>CheckStakeModifierCheckpoints(height, checksum)</c>; for height 0 it
    /// requires the computed checksum to equal that pinned value. Because the generated coin mines a
    /// <i>different</i> genesis (new coinbase message and nonce), its height-0 checksum differs, so the
    /// daemon aborts with <c>"Rejected by stake modifier checkpoint height=0"</c> and never loads genesis
    /// (note: regtest's network ID is "regtest", not "test", so it takes the main-map branch — the
    /// height-0 entry gates regtest too).
    /// </para>
    /// <para>
    /// Removing just the two <c>( 0, 0x0e00670bu )</c> lines makes <c>count(0) == 0</c>, so the check
    /// returns <c>true</c> at height 0 and the mined genesis is accepted. The remaining historical
    /// entries (height ≥ 19080) are inert for a fresh chain that starts from a new genesis, so they are
    /// left in place.
    /// </para>
    /// </remarks>
    private static void PatchStakeModifierCheckpoints(string outRoot)
    {
        string path = Path.Combine(outRoot, KernelRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string c = File.ReadAllText(path);

        // The identical height-0 line opens BOTH maps, so it occurs exactly twice; drop both. Anchoring
        // on the full `( 0, 0x0e00670bu )` literal (the genesis checkpoint) avoids touching any other
        // height entry. Tolerate interior spacing via regex.
        var rx = new Regex(
            @"^[ \t]*\(\s*0,\s*0x0e00670bu\s*\)\s*\r?\n",
            RegexOptions.Multiline, TimeSpan.FromSeconds(5));
        MatchCollection matches = rx.Matches(c);
        if (matches.Count != 2)
        {
            throw new PatchAnchorException(
                $"expected exactly two height-0 stake-modifier checkpoint lines in {KernelRel}, found {matches.Count}");
        }

        c = rx.Replace(c, string.Empty);
        File.WriteAllText(path, c);
    }

    private static void PatchChainParamsBase(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsBaseRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string c = File.ReadAllText(path);

        // Peercoin's CreateBaseChainParams uses the 3-arg form
        // `make_unique<CBaseChainParams>("<label>", <rpcPort>, <onionPort>)`; only the RPC (middle)
        // port is repointed, the onion port is preserved. Labels: main "" / testnet "testnet3"
        // / regtest "regtest" (the SIGNET entry keeps its base ports).
        c = PatchRpcPort(c, "", spec.Networks["main"].RpcPort);
        c = PatchRpcPort(c, "testnet3", spec.Networks["testnet"].RpcPort);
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
            $"(?<lead>CBaseChainParams>\\(\"{Regex.Escape(label)}\", )\\d+(?<tail>, \\d+\\))";
        var rx = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(5));
        return rx.IsMatch(c)
            ? rx.Replace(c, m => m.Groups["lead"].Value + rpcPort.ToString(CultureInfo.InvariantCulture) + m.Groups["tail"].Value)
            : c;
    }

    /// <summary>
    /// Renames the daemon/cli/tx triple from <c>peercoind</c>/<c>peercoin-cli</c>/<c>peercoin-tx</c>
    /// to the coin's branding in the autotools <c>src/Makefile.am</c>. Automake derives a program's
    /// build inputs from variables whose name is the program name with non-alphanumerics turned into
    /// <c>_</c> (e.g. <c>peercoind_SOURCES</c>, <c>peercoin_cli_LDADD</c>), so renaming the
    /// <c>bin_PROGRAMS</c> entries alone is not enough — both the entries and every line-leading
    /// per-program variable are renamed via <see cref="MakefileProgramRenamer"/>. The build then emits
    /// <c>{binaryName}d</c> as the daemon. Peercoin's <c>peercoin-node</c>/<c>peercoin-wallet</c>/
    /// <c>peercoin-util</c>/<c>peercoin-chainstate</c> programs are left untouched.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "peercoin", b.BinaryName);
        File.WriteAllText(path, m);
    }

    /// <summary>
    /// Ensures the headers the self-mining loop needs are included: <c>&lt;cstdio&gt;</c> for
    /// <c>fprintf</c> and <c>&lt;arith_uint256.h&gt;</c> for <c>arith_uint256</c>/<c>UintToArith256</c>.
    /// Peercoin's <c>src/kernel/chainparams.cpp</c> includes neither, so both are injected after the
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
                + "Peercoin's genesis is a SHA-256d PoW block (nFlags==0); CBlockHeader::GetHash() is "
                + "SHA-256d and the daemon PoW-checks the genesis at startup, so the mined nonce satisfies "
                + "both the hashGenesisBlock assert and CheckProofOfWork. Read the GENESISMINE line from "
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
        sb.Append("Generated by CoinCreators from Peercoin ").Append(spec.BaseVersion)
            .Append(" — first Proof-of-Stake coin (PoW/PoS hybrid), genesis PoW algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("The genesis is a **SHA-256d Proof-of-Work block** (`nFlags == 0`) and is mined by the");
        sb.AppendLine("daemon on the box: `CBlockHeader::GetHash()` is SHA-256d and the daemon PoW-checks the");
        sb.AppendLine("genesis at startup, so the mined nonce satisfies both the `hashGenesisBlock` assert and");
        sb.AppendLine("`CheckProofOfWork`. On first start each network prints a `GENESISMINE` line on stderr —");
        sb.AppendLine("pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Peercoin is a Bitcoin-Core-23+-era autotools tree with FOUR networks");
        sb.AppendLine("(main/testnet/signet/regtest); only main/testnet/regtest are re-identified.");
        sb.AppendLine("The genesis being PoW, a fresh regtest chain reaches height 0 without staking.");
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
