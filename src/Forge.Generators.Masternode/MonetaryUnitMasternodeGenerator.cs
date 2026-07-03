using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a MonetaryUnit (MUE) clone. MonetaryUnit is a PIVX/Phore-lineage coin (Bitcoin-Core-0.10-era
/// autotools tree, boost <c>list_of</c>/<c>map_list_of</c>, <c>CBigNum</c>) with <b>legacy masternodes</b>
/// (spork-driven; no DIP3/BLS). Block production is Proof-of-Stake after <c>nLastPOWBlock</c>, but the
/// <b>genesis (height 0) is a Proof-of-Work block</b> whose <c>CBlockHeader::GetHash()</c> is plain
/// <b>SHA-256d</b> (<c>Hash(BEGIN(nVersion), END(nNonce))</c>  -  confirmed in <c>src/primitives/block.cpp</c>;
/// the <c>nVersion &lt; 4</c> branch returns the same SHA-256d). The genesis is therefore mineable by the
/// daemon on the build box. As with the other exotic-genesis generators, this one copies the base tree,
/// rewrites the chain identity in <c>src/chainparams.cpp</c> (timestamp, magic bytes, P2P port, base58
/// prefixes, bech32 HRP) per network, turns every genesis-hash assert into a self-mining loop so the daemon
/// mines its own SHA-256d genesis on first start, and prints a <c>GENESISMINE</c> line on stderr for the box
/// to harvest. The result carries an empty genesis dictionary; the real constants are emitted by the daemon.
/// </summary>
/// <remarks>
/// <para>
/// This MUE tree predates the modern <see cref="GenesisH0"/> conventions, so it CANNOT use
/// <c>GenesisH0.InjectMiningLoops</c>  -  that helper matches the <c>assert(consensus.hashGenesisBlock ==
/// uint256S("0x..."))</c> form and emits an <c>arith_uint256</c>/<c>SetCompact</c> loop. MUE instead uses:
/// <list type="bullet">
/// <item>the old <c>uint256("0x...")</c> assert form (no <c>S</c>) against the free <c>hashGenesisBlock</c>
/// member (not <c>consensus.hashGenesisBlock</c>);</item>
/// <item>inline genesis construction (no <c>CreateGenesisBlock</c> convenience overload)  -  the coinbase is
/// built by hand and <c>genesis.nNonce</c>/<c>nTime</c>/<c>nBits</c> are assigned directly;</item>
/// <item><c>CBigNum().SetCompact(genesis.nBits).getuint256()</c> for the PoW target (not
/// <c>arith_uint256</c>);</item>
/// <item>the QUOTE include form <c>#include "chainparams.h"</c>.</item>
/// </list>
/// So this generator writes its OWN bespoke per-network mining loop using the APIs present in this tree
/// (<c>CBigNum</c>, <c>uint256</c>), emitting the same <c>GENESISMINE nbits=.. nonce=.. time=.. hash=..
/// merkle=..</c> stderr line the build box harvests. No extra includes are needed: <c>bignum.h</c>,
/// <c>uint256.h</c> and <c>&lt;cstdio&gt;</c>'s <c>fprintf</c> are already reachable from this translation
/// unit (the file uses <c>LogPrintf</c>/<c>std::cout</c> and <c>CBigNum</c> in the base's own
/// <c>regenerate</c> block).
/// </para>
/// <para>
/// THREE re-identified networks (<c>CMainParams</c>/<c>CTestNetParams</c>/<c>CRegTestParams</c>); a fourth
/// <c>CUnitTestParams</c> (no genesis assert, never selected by our flows) is left untouched. The genesis
/// <c>nBits</c> is the easy <c>0x207fffff</c> target on EVERY network already (mainnet sets it explicitly;
/// testnet/regtest inherit it), so the SHA-256d grind is instant everywhere  -  no regtest-nBits lowering is
/// required (unlike Kobocoin).
/// </para>
/// <para>
/// PoS neutralisations confirmed from source and handled here:
/// <list type="bullet">
/// <item><b>height-0 stake-modifier checkpoint</b>  -  <c>src/kernel.cpp</c> pins
/// <c>mapStakeModifierCheckpoints = map_list_of(0, 0xfd11f4e7u)</c> (the checksum of MUE's OWN genesis).
/// <c>AddToBlockIndex()</c> computes the height-0 checksum and runs <c>CheckStakeModifierCheckpoints(0, ...)</c>;
/// a freshly mined genesis has a different checksum. In THIS tree the mismatch is only <c>LogPrintf</c>'d
/// (non-fatal, and <c>fTestNet</c> short-circuits it to <c>true</c> for testnet/regtest), but we drop the
/// height-0 entry anyway  -  faithful to the Peercoin pattern, it removes the warning and any latent
/// enforcement on mainnet. Handled by <see cref="PatchStakeModifierCheckpoint"/>.</item>
/// <item><b>genesis coinbase reward cap (bad-cb-amount)</b>  -  NOT present / not applicable: MUE's inline
/// genesis output is <c>txNew.vout[0].SetEmpty()</c> (reward 0, like Peercoin/Kobocoin), so no recipe reward
/// is threaded into the genesis and there is nothing to cap. <c>spec.GenesisRewardSatoshis</c> is
/// informational only here.</item>
/// <item><b>regtest hard genesis target</b>  -  NOT present: regtest already ships <c>0x207fffff</c>.</item>
/// </list>
/// Flagged box-remaining (NOT patched here): legacy masternodes are spork-driven (no
/// <c>nMasternodePaymentsStartBlock</c> in chainparams), so masternode activation is configured on the box
/// via the spork key, not at generation time.
/// </para>
/// </remarks>
public sealed class MonetaryUnitMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";
    private const string KernelRel = "src/kernel.cpp";

    // Shared genesis-helper literal: the genesis coinbase message (one global edit). MUE builds the
    // coinbase inline (no CreateGenesisBlock overload), so pszTimestamp is the only shared literal.
    // The genesis output is SetEmpty(), so there is no genesis output pubkey hex to patch.
    private const string OrigPszTimestamp =
        "\"Bitcoin Block #544381: 0000000000000000000d5d1647cd5174020d034977a7a133b1aed48df6671818\"";

    // The height-0 stake-modifier checkpoint (the checksum of MUE's own genesis), in src/kernel.cpp.
    private const string OrigStakeModifierMap =
        "boost::assign::map_list_of(0, 0xfd11f4e7u);";

    private const string NewStakeModifierMap =
        "std::map<int, unsigned int>(); // height-0 genesis checkpoint dropped for self-mined genesis";

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.MonetaryUnit;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.MonetaryUnit;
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

            PatchStakeModifierCheckpoint(context.OutputPath);
            files.Add(new GeneratedFile(KernelRel, "height-0 stake-modifier checkpoint dropped (else the self-mined genesis mismatches the pinned checksum)"));

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names rebranded (autotools)"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (sha256d, mined by the daemon on the box)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box, so no managed constants are produced.
            var genesis = new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase);
            return new GenerationResult(true, files, [], genesis);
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

        // One global edit to the shared genesis coinbase message. The genesis output is SetEmpty(),
        // so there is no genesis output pubkey hex to patch.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        // Per-network identity. MUE keeps the genesis nBits at the easy 0x207fffff on every network
        // (mainnet sets it explicitly as `0x207fffff;;`, testnet/regtest inherit it), so the SHA-256d
        // grind is instant everywhere and we do NOT touch the genesis target.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], "Mainnet",
            origMagic: [0x91, 0xc4, 0xfd, 0xea], origPort: 19687,
            origPubkeyPrefix: 16, origScriptPrefix: 76, origSecretPrefix: 126,
            origBech32: "mu",
            origGenesisHash: "0x0b58ed450b3819ca54ab0054c4d220ca4f887d21c9e55d2a333173adf76d987f",
            origFixedSeeds: "pnSeed6_main", origGenesisNTime: 1536266133);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], "Testnet",
            origMagic: [0x47, 0x76, 0x65, 0xbd], origPort: 19685,
            origPubkeyPrefix: 139, origScriptPrefix: 19, origSecretPrefix: 239,
            origBech32: "tm",
            origGenesisHash: "0x7fbf5849b7a8602fecd2d5e4465b3d4f0bfb482b02c87388b925009d14ba7e42",
            origFixedSeeds: "pnSeed6_test", origGenesisNTime: 1505224800);

        // Regtest inherits testnet's base58 prefixes; it clears seeds itself (no fixed-seeds anchor).
        // Its genesis nTime is set inline (1505224800), same as testnet.
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], "Regtestnet",
            origMagic: [0xa2, 0xcf, 0x7e, 0xad], origPort: 19685,
            origPubkeyPrefix: 139, origScriptPrefix: 19, origSecretPrefix: 239,
            origBech32: "murt",
            origGenesisHash: "0x613e35c5b607586d3f5b8b109d162eac5fca0be0b0fa282277092e8dea8af138",
            origFixedSeeds: null, origGenesisNTime: 1505224800);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, string logTag,
        byte[] origMagic, int origPort,
        int origPubkeyPrefix, int origScriptPrefix, int origSecretPrefix,
        string origBech32, string origGenesisHash, string? origFixedSeeds, uint origGenesisNTime)
    {
        // Genesis nTime: MUE assigns `genesis.nTime = <literal>;` inline per network. Apply the recipe
        // nTime so the mined genesis carries the recipe's timestamp. (Mainnet's nTime line is unique to
        // its region; testnet/regtest each set the same 1505224800 literal in their own region, which
        // ReplaceInRegion scopes correctly.)
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"genesis.nTime = {origGenesisNTime.ToString(CultureInfo.InvariantCulture)};",
            $"genesis.nTime = {net.NTime.ToString(CultureInfo.InvariantCulture)};");

        // Magic bytes (pchMessageStart[0..3]).
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]:x2};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        // P2P port. (Testnet and regtest both ship nDefaultPort = 19685  -  each in its own region  -  so
        // ReplaceInRegion scopes the edit; mainnet is 19687.)
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // base58 prefixes. MUE writes `std::vector<unsigned char>(1, N)` (comma + space). Regtest
        // inherits testnet's prefixes but does NOT re-declare them in its own region, so the regtest
        // call passes testnet's originals and they simply won't be found there  -  guard with a tolerant
        // region-regex that is a no-op when absent.
        c = ReplaceBase58IfPresent(c, region, "PUBKEY_ADDRESS", origPubkeyPrefix, net.PubkeyAddressPrefix);
        c = ReplaceBase58IfPresent(c, region, "SCRIPT_ADDRESS", origScriptPrefix, net.ScriptAddressPrefix);
        c = ReplaceBase58IfPresent(c, region, "SECRET_KEY", origSecretPrefix, net.SecretKeyPrefix);

        // bech32 HRP (MUE carries one per network: mu / tm / murt).
        if (!string.IsNullOrEmpty(net.Bech32Hrp))
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"bech32_hrp = \"{origBech32}\";",
                $"bech32_hrp = \"{net.Bech32Hrp}\";");
        }

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds and add the
        // configured ones. MUE uses the convertSeed6(vFixedSeeds, <var>, ARRAYLEN(<var>)) form, which is
        // distinct from the SeedSpec6/uint8_t array forms SeedNodes.ReplacementForFixedSeeds emits  -  so
        // we splice in our own convertSeed6-shaped replacement (a static SeedSpec6[] + the convert call).
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"convertSeed6(vFixedSeeds, {origFixedSeeds}, ARRAYLEN({origFixedSeeds}));",
                BuildConvertSeed6Replacement(net.Seeds));
        }

        // Genesis self-mining. MUE's genesis is a SHA-256d PoW block built inline; the daemon's
        // CheckBlockHeader PoW-checks it. Replace the (hashGenesisBlock + merkle) assert pair with a
        // bespoke CBigNum nonce grind that satisfies both the assert and CheckProofOfWork, and prints a
        // GENESISMINE line on stderr for the box to harvest. The merkle assert is dropped (the coinbase
        // message changed, so the merkle root changed).
        c = InjectGenesisMiningLoop(c, region, origGenesisHash, logTag);

        return c;
    }

    /// <summary>
    /// Replaces a single base58 prefix assignment inside a region, tolerating its absence (regtest
    /// inherits testnet's prefixes without re-declaring them). MUE writes
    /// <c>base58Prefixes[KEY] = std::vector&lt;unsigned char&gt;(1, N);</c> with inline comments after,
    /// so we anchor a region-regex on the assignment and replace only the value literal.
    /// </summary>
    private static string ReplaceBase58IfPresent(string c, string region, string key, int origPrefix, int newPrefix)
    {
        (int start, int end) = LocateRegion(c, region);
        string body = c[start..end];
        string anchor = $"base58Prefixes[{key}] = std::vector<unsigned char>(1, {origPrefix.ToString(CultureInfo.InvariantCulture)});";
        if (!body.Contains(anchor, StringComparison.Ordinal))
        {
            return c;
        }

        string replacement = $"base58Prefixes[{key}] = std::vector<unsigned char>(1, {newPrefix.ToString(CultureInfo.InvariantCulture)});";
        return PatchSetEngine.ReplaceInRegion(c, region, anchor, replacement);
    }

    /// <summary>
    /// Rewrites the (hashGenesisBlock + merkle) assert pair for one network into a SHA-256d self-mining
    /// loop using MUE's own <c>CBigNum</c>/<c>uint256</c> APIs. The loop grinds <c>genesis.nNonce</c>
    /// until <c>genesis.GetHash() &lt;= target(nBits)</c>, sets <c>hashGenesisBlock</c>, and prints a
    /// <c>GENESISMINE</c> line on stderr. The merkle assert is dropped. Each network's hashGenesisBlock
    /// assert is unique (different pinned hash), so we anchor on the exact original hash literal.
    /// </summary>
    private static string InjectGenesisMiningLoop(string c, string region, string origGenesisHash, string logTag)
    {
        // Hash assert -> mining loop. The merkle literal is identical across all three networks
        // (0x72aead...), so the merkle assert is matched by a region-scoped regex and dropped.
        string hashAssert = $"assert(hashGenesisBlock == uint256(\"{origGenesisHash}\"));";

        string loop =
            "{ uint256 hashTarget = CBigNum().SetCompact(genesis.nBits).getuint256(); "
            + "while (genesis.GetHash() > hashTarget) { ++genesis.nNonce; "
            + "if (genesis.nNonce == 0) { ++genesis.nTime; } } "
            + "hashGenesisBlock = genesis.GetHash(); "
            + "fprintf(stderr, \"GENESISMINE net=" + logTag + " nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
            + "genesis.nBits, genesis.nNonce, genesis.nTime, "
            + "genesis.GetHash().ToString().c_str(), genesis.hashMerkleRoot.ToString().c_str()); }";

        c = PatchSetEngine.ReplaceInRegion(c, region, hashAssert, loop);

        // Drop the merkle assert in this region (region-scoped so the identical literal in the other two
        // networks is left for their own passes).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"assert\(genesis\.hashMerkleRoot == uint256\(""0x[0-9a-fA-F]+""\)\);",
            "/* merkle assert removed for mining */");

        return c;
    }

    /// <summary>
    /// Builds a <c>convertSeed6</c>-shaped fixed-seeds replacement for MUE: an anonymous static
    /// <c>SeedSpec6[]</c> table built from the recipe seeds, plus the <c>convertSeed6(...)</c> call. MUE's
    /// <c>SeedSpec6</c> is <c>{ uint8_t addr[16]; uint16_t port; }</c>; we encode each IPv4 seed as an
    /// IPv4-mapped IPv6 address (<c>::ffff:a.b.c.d</c>). DNS-name seeds cannot be expressed in this
    /// compiled table, so they are skipped here (the network's <c>vSeeds</c> DNS seeds still bootstrap).
    /// </summary>
    private static string BuildConvertSeed6Replacement(IReadOnlyList<string> seeds)
    {
        var sb = new StringBuilder();
        sb.Append("{ static const SeedSpec6 forgeFixedSeeds[] = {");
        int emitted = 0;
        foreach (string seed in seeds)
        {
            string host = seed;
            int port = 19687;
            int colon = seed.LastIndexOf(':');
            if (colon > 0 && int.TryParse(seed.AsSpan(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p))
            {
                host = seed[..colon];
                port = p;
            }

            if (!System.Net.IPAddress.TryParse(host, out System.Net.IPAddress? ip)
                || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                continue; // skip DNS / non-IPv4 seeds (not expressible in the compiled SeedSpec6 table)
            }

            byte[] v4 = ip.GetAddressBytes();
            // IPv4-mapped IPv6: 10 zero bytes, 0xff, 0xff, then the 4 IPv4 bytes.
            string v4Hex = string.Format(
                CultureInfo.InvariantCulture,
                "0x{0:x2},0x{1:x2},0x{2:x2},0x{3:x2}",
                v4[0], v4[1], v4[2], v4[3]);
            sb.Append(" {{");
            for (int i = 0; i < 10; i++)
            {
                sb.Append("0x00,");
            }

            sb.Append("0xff,0xff,");
            sb.Append(v4Hex);
            sb.Append("}, ");
            sb.Append(port.ToString(CultureInfo.InvariantCulture));
            sb.Append("},");
            emitted++;
        }

        sb.Append(" };");
        if (emitted == 0)
        {
            // No usable IPv4 seeds: just clear the compiled fixed seeds.
            return "vFixedSeeds.clear();";
        }

        sb.Append(" convertSeed6(vFixedSeeds, forgeFixedSeeds, ARRAYLEN(forgeFixedSeeds)); }");
        return sb.ToString();
    }

    /// <summary>
    /// Drops MonetaryUnit's height-0 stake-modifier hard checkpoint in <c>src/kernel.cpp</c> so the
    /// self-mined genesis is not rejected (or, in this tree, warned about) by
    /// <c>CheckStakeModifierCheckpoints</c>. The base pins <c>map_list_of(0, 0xfd11f4e7u)</c>  -  the
    /// checksum of MUE's OWN genesis  -  and <c>AddToBlockIndex()</c> checks the height-0 checksum against
    /// it. A freshly mined genesis has a different checksum, so we replace the whole map initialiser with
    /// an empty map (<c>count(0) == 0</c> => the check returns <c>true</c>). The remaining logic is inert
    /// for a fresh chain.
    /// </summary>
    private static void PatchStakeModifierCheckpoint(string outRoot)
    {
        string path = Path.Combine(outRoot, KernelRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string c = File.ReadAllText(path);
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigStakeModifierMap, NewStakeModifierMap);
        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Renames the autotools program names (<c>monetaryunitd</c>/<c>monetaryunit-cli</c>/
    /// <c>monetaryunit-tx</c>) to the coin branding via <see cref="MakefileProgramRenamer"/> (both the
    /// <c>bin_PROGRAMS</c> entries and the matching per-program automake variable prefixes, where '-'
    /// becomes '_'). The build then emits <c>{binaryName}d</c> as the daemon.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileAmRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "monetaryunit", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "sha256d",
            ["note"] = "Genesis is mined by the daemon on first start (bespoke compile-and-mine loop). "
                + "MonetaryUnit's genesis is a SHA-256d PoW block (CBlockHeader::GetHash() is SHA-256d) "
                + "and the daemon PoW-checks the genesis at startup, so the mined nonce satisfies both the "
                + "hashGenesisBlock assert and CheckProofOfWork. Read the GENESISMINE line from stderr and "
                + "pin the printed hash for production checkpoints.",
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
        sb.Append("Generated by Forge from MonetaryUnit ").Append(spec.BaseVersion)
            .AppendLine("  -  PIVX/Phore-lineage masternode chain (legacy spork-driven masternodes, no DIP3/BLS).");
        sb.AppendLine();
        sb.AppendLine("Block production is Proof-of-Stake after `nLastPOWBlock`, but the **genesis (height 0)");
        sb.AppendLine("is a SHA-256d Proof-of-Work block** and is mined by the daemon on the box:");
        sb.AppendLine("`CBlockHeader::GetHash()` is SHA-256d and the daemon PoW-checks the genesis at startup,");
        sb.AppendLine("so the mined nonce satisfies both the `hashGenesisBlock` assert and `CheckProofOfWork`.");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("The genesis output is empty (`SetEmpty()`), so `genesisRewardSatoshis` is informational.");
        sb.AppendLine("Height-0 stake-modifier checkpoint dropped in `src/kernel.cpp` so the self-mined genesis");
        sb.AppendLine("is accepted. THREE networks (main/testnet/regtest) with bech32 HRPs (mu/tm/murt); all");
        sb.AppendLine("ship the easy 0x207fffff genesis target, so the grind is instant on every network.");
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
            sb.Append("- bech32 hrp: ").AppendLine(string.IsNullOrEmpty(net.Bech32Hrp) ? "(base default)" : net.Bech32Hrp);
            sb.AppendLine();
        }

        File.WriteAllText(Path.Combine(outRoot, "COIN.md"), sb.ToString());
    }

    /// <summary>Locates a region as [anchorStart, nextClassOrEof), matching PatchSetEngine's scoping.</summary>
    private static (int Start, int End) LocateRegion(string content, string regionAnchor)
    {
        int start = content.IndexOf(regionAnchor, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new PatchAnchorException($"region anchor [{regionAnchor}] not found");
        }

        int searchFrom = start + regionAnchor.Length;
        int next = content.IndexOf("\nclass ", searchFrom, StringComparison.Ordinal);
        int end = next < 0 ? content.Length : next;
        return (start, end);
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
