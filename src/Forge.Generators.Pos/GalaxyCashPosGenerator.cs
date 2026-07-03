using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Pos;

/// <summary>
/// Generates a GalaxyCash clone. GalaxyCash is a PoW/PoS-hybrid whose block <c>GetHash()</c>
/// DISPATCHES on <c>nVersion</c> (X11=10, X13=11, SHA256d=12, Blake2s=13, and the DEFAULT  -  which the
/// genesis's <c>nVersion=9</c> falls into  -  is <b>X12</b>). The genesis therefore hashes X12, which
/// cannot be mined in managed code, so this generator uses <see cref="GenesisH0"/> to turn the
/// (single) genesis-hash assert into a self-mining loop and lets the daemon mine its own X12 genesis
/// on first start.
/// </summary>
/// <remarks>
/// <para>GalaxyCash diverges from the other PoS generators in several ways the patches account for:
/// <list type="bullet">
/// <item>Its <c>CreateGenesisBlock</c> convenience overload is an UNUSUAL 5-arg form
/// <c>(nTimeTx, nTimeBlock, nNonce, nBits, nVersion)</c>  -  two separate time fields (transaction time
/// and block time), NO genesis-reward arg, and an EMPTY <c>genesisOutputScript</c> (so there is NO
/// genesis output pubkey to patch). Only <c>pszTimestamp</c> is rewritten on the shared helper.</item>
/// <item>Main/testnet pass <c>UintToArith256(consensus.powLimit).GetCompact()</c> as the nBits arg
/// (not a literal), with <c>nVersion=9</c> (-> X12). Regtest passes a literal <c>0x1d0fffff</c> with
/// <c>nVersion=1</c> (1 also falls into the default -> X12 branch). The generator repoints every
/// per-network genesis call to the recipe's nTime/nBits with the nonce zeroed (the self-mining loop
/// increments it), keeping <c>nVersion=9</c> so all networks self-mine X12 consistently. The recipe's
/// regtest nBits should be <c>0x207fffff</c> for an instant grind.</item>
/// <item>ONLY <c>CMainParams</c> carries a <c>hashGenesisBlock</c> assert (single-line) plus a merkle
/// assert; testnet/regtest have NO genesis assert and self-accept via
/// <c>consensus.hashGenesisBlock = genesis.GetHash()</c>. <see cref="GenesisH0"/> injects one mining
/// loop (mainnet) and drops the one merkle assert.</item>
/// <item>CRITICAL  -  every other reference to the OLD genesis chain that the daemon would assert
/// against is neutralised, or the daemon aborts at startup: main+testnet <c>nMinimumChainWork</c>
/// (real work) -> <c>0x00</c>; main+testnet <c>defaultAssumeValid</c> (note the base uses
/// <c>uint256(...)</c>, NOT <c>uint256S</c>) -> <c>uint256S("0x00")</c>; mainnet <c>BIP34Hash</c>
/// (a real height-1 hash) -> <c>uint256()</c>; mainnet (12-entry, includes the height-0 old genesis)
/// and testnet (height-0 old genesis) <c>checkpointData</c> maps -> emptied.</item>
/// <item>ANGLE-bracket includes with <c>&lt;arith_uint256.h&gt;</c> already present, so
/// <see cref="GenesisH0"/> auto-adds <c>&lt;cstdio&gt;</c> for the loop's <c>fprintf</c> itself.</item>
/// <item>Binaries are <c>galaxycashd</c>/<c>galaxycash-cli</c>/<c>galaxycash-tx</c>; no masternode,
/// no SegWit <c>bech32_hrp</c> patching (GalaxyCash's bech32 HRP is a fixed literal not branded here).</item>
/// </list>
/// The result carries an empty genesis dictionary; the real constants are emitted by the daemon on
/// the build box.</para>
/// </remarks>
public sealed class GalaxyCashPosGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // GalaxyCash's vendored libsecp256k1 is a transitional copy: src/secp256k1/src/ecmult.h does
    // `#include "scratch.h"` and the tree uses the FRAME-based scratch API
    // (secp256k1_scratch_allocate_frame / _deallocate_frame / _alloc(scratch,size) / _max_allocation,
    // and secp256k1.c calls secp256k1_scratch_create(&ctx->error_callback, max_size) /
    // secp256k1_scratch_destroy(scratch))  -  but scratch.h AND scratch_impl.h are MISSING from their
    // tree, so the build dies with "scratch.h: No such file or directory". The matching upstream is
    // bitcoin-core/secp256k1 @ 6fe50439ae54abee820d2c1a9c686e5c0b2730f3 ("scratch: add stack frame
    // support", 2018-03-20)  -  the era BEFORE error_callback was threaded into every scratch fn
    // (c2b028a2, 2019) and BEFORE frames were replaced by checkpoints (98836b11, 2019). Its
    // signatures match GalaxyCash's call sites exactly (secp256k1_callback{fn,data},
    // checked_malloc(cb,size), secp256k1_scratch_space typedef alias all line up), so dropping these
    // two headers in completes the tree with zero API mismatch. We write them into the copied tree.
    private const string SecpSrcRel = "src/secp256k1/src";

    private const string ScratchH =
        "/**********************************************************************\n" +
        " * Copyright (c) 2017 Andrew Poelstra                                 *\n" +
        " * Distributed under the MIT software license, see the accompanying   *\n" +
        " * file COPYING or http://www.opensource.org/licenses/mit-license.php.*\n" +
        " **********************************************************************/\n" +
        "\n" +
        "#ifndef _SECP256K1_SCRATCH_\n" +
        "#define _SECP256K1_SCRATCH_\n" +
        "\n" +
        "#define SECP256K1_SCRATCH_MAX_FRAMES\t5\n" +
        "\n" +
        "/* The typedef is used internally; the struct name is used in the public API\n" +
        " * (where it is exposed as a different typedef) */\n" +
        "typedef struct secp256k1_scratch_space_struct {\n" +
        "    void *data[SECP256K1_SCRATCH_MAX_FRAMES];\n" +
        "    size_t offset[SECP256K1_SCRATCH_MAX_FRAMES];\n" +
        "    size_t frame_size[SECP256K1_SCRATCH_MAX_FRAMES];\n" +
        "    size_t frame;\n" +
        "    size_t max_size;\n" +
        "    const secp256k1_callback* error_callback;\n" +
        "} secp256k1_scratch;\n" +
        "\n" +
        "static secp256k1_scratch* secp256k1_scratch_create(const secp256k1_callback* error_callback, size_t max_size);\n" +
        "\n" +
        "static void secp256k1_scratch_destroy(secp256k1_scratch* scratch);\n" +
        "\n" +
        "/** Attempts to allocate a new stack frame with `n` available bytes. Returns 1 on success, 0 on failure */\n" +
        "static int secp256k1_scratch_allocate_frame(secp256k1_scratch* scratch, size_t n, size_t objects);\n" +
        "\n" +
        "/** Deallocates a stack frame */\n" +
        "static void secp256k1_scratch_deallocate_frame(secp256k1_scratch* scratch);\n" +
        "\n" +
        "/** Returns the maximum allocation the scratch space will allow */\n" +
        "static size_t secp256k1_scratch_max_allocation(const secp256k1_scratch* scratch, size_t n_objects);\n" +
        "\n" +
        "/** Returns a pointer into the most recently allocated frame, or NULL if there is insufficient available space */\n" +
        "static void *secp256k1_scratch_alloc(secp256k1_scratch* scratch, size_t n);\n" +
        "\n" +
        "#endif\n";

    private const string ScratchImplH =
        "/**********************************************************************\n" +
        " * Copyright (c) 2017 Andrew Poelstra                                 *\n" +
        " * Distributed under the MIT software license, see the accompanying   *\n" +
        " * file COPYING or http://www.opensource.org/licenses/mit-license.php.*\n" +
        " **********************************************************************/\n" +
        "\n" +
        "#ifndef _SECP256K1_SCRATCH_IMPL_H_\n" +
        "#define _SECP256K1_SCRATCH_IMPL_H_\n" +
        "\n" +
        "#include \"scratch.h\"\n" +
        "\n" +
        "/* Using 16 bytes alignment because common architectures never have alignment\n" +
        " * requirements above 8 for any of the types we care about. In addition we\n" +
        " * leave some room because currently we don't care about a few bytes.\n" +
        " * TODO: Determine this at configure time. */\n" +
        "#define ALIGNMENT 16\n" +
        "\n" +
        "static secp256k1_scratch* secp256k1_scratch_create(const secp256k1_callback* error_callback, size_t max_size) {\n" +
        "    secp256k1_scratch* ret = (secp256k1_scratch*)checked_malloc(error_callback, sizeof(*ret));\n" +
        "    if (ret != NULL) {\n" +
        "        memset(ret, 0, sizeof(*ret));\n" +
        "        ret->max_size = max_size;\n" +
        "        ret->error_callback = error_callback;\n" +
        "    }\n" +
        "    return ret;\n" +
        "}\n" +
        "\n" +
        "static void secp256k1_scratch_destroy(secp256k1_scratch* scratch) {\n" +
        "    if (scratch != NULL) {\n" +
        "        VERIFY_CHECK(scratch->frame == 0);\n" +
        "        free(scratch);\n" +
        "    }\n" +
        "}\n" +
        "\n" +
        "static size_t secp256k1_scratch_max_allocation(const secp256k1_scratch* scratch, size_t objects) {\n" +
        "    size_t i = 0;\n" +
        "    size_t allocated = 0;\n" +
        "    for (i = 0; i < scratch->frame; i++) {\n" +
        "        allocated += scratch->frame_size[i];\n" +
        "    }\n" +
        "    if (scratch->max_size - allocated <= objects * ALIGNMENT) {\n" +
        "        return 0;\n" +
        "    }\n" +
        "    return scratch->max_size - allocated - objects * ALIGNMENT;\n" +
        "}\n" +
        "\n" +
        "static int secp256k1_scratch_allocate_frame(secp256k1_scratch* scratch, size_t n, size_t objects) {\n" +
        "    VERIFY_CHECK(scratch->frame < SECP256K1_SCRATCH_MAX_FRAMES);\n" +
        "\n" +
        "    if (n <= secp256k1_scratch_max_allocation(scratch, objects)) {\n" +
        "        n += objects * ALIGNMENT;\n" +
        "        scratch->data[scratch->frame] = checked_malloc(scratch->error_callback, n);\n" +
        "        if (scratch->data[scratch->frame] == NULL) {\n" +
        "            return 0;\n" +
        "        }\n" +
        "        scratch->frame_size[scratch->frame] = n;\n" +
        "        scratch->offset[scratch->frame] = 0;\n" +
        "        scratch->frame++;\n" +
        "        return 1;\n" +
        "    } else {\n" +
        "        return 0;\n" +
        "    }\n" +
        "}\n" +
        "\n" +
        "static void secp256k1_scratch_deallocate_frame(secp256k1_scratch* scratch) {\n" +
        "    VERIFY_CHECK(scratch->frame > 0);\n" +
        "    scratch->frame -= 1;\n" +
        "    free(scratch->data[scratch->frame]);\n" +
        "}\n" +
        "\n" +
        "static void *secp256k1_scratch_alloc(secp256k1_scratch* scratch, size_t size) {\n" +
        "    void *ret;\n" +
        "    size_t frame = scratch->frame - 1;\n" +
        "    size = ((size + ALIGNMENT - 1) / ALIGNMENT) * ALIGNMENT;\n" +
        "\n" +
        "    if (scratch->frame == 0 || size + scratch->offset[frame] > scratch->frame_size[frame]) {\n" +
        "        return NULL;\n" +
        "    }\n" +
        "    ret = (void *) ((unsigned char *) scratch->data[frame] + scratch->offset[frame]);\n" +
        "    memset(ret, 0, size);\n" +
        "    scratch->offset[frame] += size;\n" +
        "\n" +
        "    return ret;\n" +
        "}\n" +
        "\n" +
        "#endif\n";

    // The shared 5-arg CreateGenesisBlock helper's pszTimestamp (one global edit). The helper's
    // genesisOutputScript is empty, so there is no genesis output pubkey to patch.
    private const string OrigPszTimestamp =
        "\"15/october/2017 The development of Galaxy Cash started.\"";

    // Per-network genesis call originals. Main/testnet are identical; regtest differs (literal nBits,
    // nVersion=1). ReplaceInRegion scopes each edit so the shared main/test literal is patched once per
    // region.
    private const string OrigMainTestGenesisCall =
        "genesis = CreateGenesisBlock(1515086697, 1515086697, 1303736, UintToArith256(consensus.powLimit).GetCompact(), 9);";
    private const string OrigRegtestGenesisCall =
        "genesis = CreateGenesisBlock(1345083810, 1345090000, 122894938, 0x1d0fffff, 1);";

    public CoinFamily Family => CoinFamily.Pos;

    public BaseChain Base => BaseChain.GalaxyCash;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.GalaxyCash
            && string.Equals(spec.Algorithm, "x12", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; old-genesis refs neutralised; X12 genesis self-mining injected"));

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names rebranded (autotools)"));

            WriteVendoredScratchHeaders(context.OutputPath);
            files.Add(new GeneratedFile(SecpSrcRel + "/scratch.h", "vendored libsecp256k1 scratch.h restored (frame-era, upstream 6fe50439)  -  GalaxyCash's tree omitted it"));
            files.Add(new GeneratedFile(SecpSrcRel + "/scratch_impl.h", "vendored libsecp256k1 scratch_impl.h restored (frame-era, upstream 6fe50439)  -  GalaxyCash's tree omitted it"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (mined by the daemon on the box)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            var genesis = new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase);
            return new GenerationResult(true, files, [], genesis);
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

        // pszTimestamp only  -  the 5-arg helper has no genesis output pubkey/reward to patch.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"],
            origGenesisCall: OrigMainTestGenesisCall,
            origMagic: [0x4e, 0xe6, 0xe6, 0x4e], origPort: 7604,
            origPubkeyPrefix: 38, origScriptPrefix: 99, origSecretPrefix: 89,
            origFixedSeeds: "pnSeed6_main",
            // Mainnet carries the height-0 old-genesis checkpoint + later real-chain pins, the
            // BIP34Hash, the real nMinimumChainWork and the (uint256, not uint256S) defaultAssumeValid.
            hasGenesisCheckpoint: true, hasBip34Hash: true, hasChainWork: true, hasAssumeValid: true);

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"],
            origGenesisCall: OrigMainTestGenesisCall,
            origMagic: [0x4e, 0xe6, 0xe6, 0x4e], origPort: 17604,
            origPubkeyPrefix: 38, origScriptPrefix: 99, origSecretPrefix: 89,
            origFixedSeeds: null, // testnet calls vSeeds.clear(); no fixed-seeds symbol assignment.
            // Testnet pins the height-0 old genesis + has real nMinimumChainWork and a uint256
            // defaultAssumeValid, but NO BIP34Hash assignment in its body.
            hasGenesisCheckpoint: true, hasBip34Hash: false, hasChainWork: true, hasAssumeValid: true);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"],
            origGenesisCall: OrigRegtestGenesisCall,
            origMagic: [0xcb, 0xf2, 0xc0, 0xef], origPort: 27604,
            origPubkeyPrefix: 111, origScriptPrefix: 196, origSecretPrefix: 239,
            origFixedSeeds: null,
            // Regtest already uses 0x00 chainwork/assumevalid, an empty checkpoint map and uint256()
            // BIP34Hash, so nothing to neutralise there.
            hasGenesisCheckpoint: false, hasBip34Hash: false, hasChainWork: false, hasAssumeValid: false);

        // Let the daemon mine its own X12 genesis. Only CMainParams has a hashGenesisBlock assert;
        // GenesisH0 turns it into a self-mining loop, drops the (one) merkle assert, and  -  since
        // GalaxyCash uses angle-bracket includes with <arith_uint256.h> already present  -  auto-adds
        // <cstdio> for the loop's fprintf. GetHash() returns X12 for nVersion=9, so no loop preamble.
        (c, _) = GenesisH0.InjectMiningLoops(c);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net,
        string origGenesisCall,
        byte[] origMagic, int origPort,
        int origPubkeyPrefix, int origScriptPrefix, int origSecretPrefix,
        string? origFixedSeeds,
        bool hasGenesisCheckpoint, bool hasBip34Hash, bool hasChainWork, bool hasAssumeValid)
    {
        // Genesis call: keep BOTH time fields = recipe nTime, zero the nonce slot (the self-mining loop
        // increments it), apply the recipe nBits, and force nVersion=9 (-> X12 via GetHash()'s default
        // branch) so every network self-mines the same algorithm the genesis is validated under.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, {net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 9);");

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

        // base58 prefixes. GalaxyCash writes `std::vector<unsigned char>(1, N)` with a comment after
        // PUBKEY_ADDRESS; the regex tolerates the comma spacing and only rewrites the value.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, {net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, {net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, {net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. GalaxyCash uses the SeedSpec6 two-arg array form.
        // Only mainnet has a fixed-seeds symbol; testnet calls vFixedSeeds.clear() (no anchor).
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // --- Neutralise every other reference to the OLD genesis/chain so the daemon does not abort ---

        // nMinimumChainWork: a fresh self-mined chain has ~zero work; the base pins real mainnet work.
        if (hasChainWork)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.nMinimumChainWork = uint256S\(""0x[0-9a-fA-F]+""\);",
                "consensus.nMinimumChainWork = uint256S(\"0x00\");");
        }

        // defaultAssumeValid: NOTE the base uses uint256(...) (not uint256S) here  -  normalise to a
        // zero uint256S so no real ancestor hash survives.
        if (hasAssumeValid)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.defaultAssumeValid = uint256\(""0x[0-9a-fA-F]+""\);",
                "consensus.defaultAssumeValid = uint256S(\"0x00\");");
        }

        // BIP34Hash: a real height-1 block hash on the old chain; clear it for a fresh chain.
        // NOTE: GalaxyCash writes the BIP34Hash literal WITHOUT a 0x prefix
        // (uint256S("000002e5...")), unlike its defaultAssumeValid which does carry 0x  -  so the
        // 0x is OPTIONAL here, or the anchor finds 0 matches and the whole generation aborts.
        if (hasBip34Hash)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                @"consensus\.BIP34Hash = uint256S\(""(?:0x)?[0-9a-fA-F]+""\);",
                "consensus.BIP34Hash = uint256();");
        }

        // checkpointData: the base pins {0, <old genesis>} (+ later real-chain heights on mainnet).
        // The height-0 pin would reject our freshly mined genesis; empty the whole map.
        if (hasGenesisCheckpoint)
        {
            c = PatchCheckpointData(c, region);
        }

        return c;
    }

    /// <summary>
    /// Replaces the <c>checkpointData = { ... };</c> block in the given region with an empty map. The
    /// GalaxyCash source uses an aggregate-init block (e.g. <c>checkpointData = { { {0, ...}, ... } };</c>
    /// on mainnet, <c>checkpointData = { { {0, ...} } };</c> on testnet); the regex matches the whole
    /// block including its trailing semicolon and substitutes an empty <c>{ {} }</c>.
    /// </summary>
    private static string PatchCheckpointData(string c, string region)
    {
        // Non-greedy [\s\S]*? so we stop at the FIRST "};" that closes this network's checkpointData.
        return PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"checkpointData = \{[\s\S]*?\};",
            "checkpointData = {\n            {}};");
    }

    /// <summary>
    /// Renames the autotools program triple (<c>galaxycashd</c>/<c>galaxycash-cli</c>/
    /// <c>galaxycash-tx</c>) to the coin branding via <see cref="MakefileProgramRenamer"/>.
    /// The <c>galaxycash-qt</c>/<c>-wallet</c> programs (different variable prefixes) are left alone.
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
        m = MakefileProgramRenamer.Rename(m, "galaxycash", b.BinaryName);
        File.WriteAllText(path, m);
    }

    /// <summary>
    /// GalaxyCash's vendored <c>src/secp256k1</c> is an incomplete/transitional copy: its
    /// <c>ecmult.h</c> does <c>#include "scratch.h"</c> and the tree uses the frame-based scratch API,
    /// but neither <c>scratch.h</c> nor <c>scratch_impl.h</c> was committed  -  the build fails with
    /// <c>scratch.h: No such file or directory</c>. We restore both from the matching upstream era
    /// (bitcoin-core/secp256k1 @ 6fe50439, "scratch: add stack frame support"), whose signatures match
    /// GalaxyCash's call sites exactly. Overwrite-safe and idempotent: re-running just rewrites the
    /// same bytes; if GalaxyCash later ships its own copies this still produces a correct tree.
    /// </summary>
    private static void WriteVendoredScratchHeaders(string outRoot)
    {
        string dir = Path.Combine(outRoot, SecpSrcRel.Replace('/', Path.DirectorySeparatorChar));
        // Only meaningful if the vendored secp256k1 tree was actually copied; if not, there is nothing
        // to repair and we must not fabricate a stray directory.
        if (!Directory.Exists(dir))
        {
            return;
        }

        File.WriteAllText(Path.Combine(dir, "scratch.h"), ScratchH);
        File.WriteAllText(Path.Combine(dir, "scratch_impl.h"), ScratchImplH);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "x12",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "GalaxyCash GetHash() dispatches on nVersion; the genesis uses nVersion=9 -> X12. "
                + "Read the GENESISMINE line from stderr and pin the printed hash. Set regtest nBits to "
                + "0x207fffff for an instant grind.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["nVersion"] = 9,
                ["algorithm"] = "x12",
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
        sb.Append("Generated by Forge from GalaxyCash ").Append(spec.BaseVersion)
            .Append("  -  PoW/PoS hybrid, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box**  -  GalaxyCash `GetHash()` dispatches on");
        sb.AppendLine("`nVersion`, and the genesis (`nVersion=9`) hashes **X12**, which cannot be mined in C#.");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("GalaxyCash's 5-arg `CreateGenesisBlock(nTimeTx, nTimeBlock, nNonce, nBits, nVersion)` has");
        sb.AppendLine("an empty genesis output script, so `genesisRewardSatoshis`/`genesisPubKeyHex` are");
        sb.AppendLine("informational only. No masternode; bech32 HRP left at the base default.");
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
