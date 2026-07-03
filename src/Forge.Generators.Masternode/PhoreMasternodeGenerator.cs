using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Phore (PHR) clone. Phore is a PIVX-lineage Proof-of-Stake coin with legacy
/// (pre-DIP3) masternodes and zerocoin. Its block <c>GetHash()</c> is <b>Quark</b> for the genesis
/// (<c>nVersion &lt; 4 -> HashQuark</c> in <c>src/primitives/block.cpp</c>; later headers switch to a
/// double-SHA over the zerocoin-accumulator-extended header), so the genesis cannot be mined in
/// managed C#. As with the PIVX/Chaincoin generators, this generator copies the base tree, rewrites
/// the chain identity in <c>src/chainparams.cpp</c> (timestamp, magic bytes, P2P port, base58
/// prefixes, bech32 HRP) per network, and injects a LEGACY-<c>uint256</c> self-mining loop (mirroring
/// <see cref="WagerrMasternodeGenerator"/>/<see cref="MonetaryUnitMasternodeGenerator"/>, NOT the
/// arith_uint256-based <see cref="GenesisH0"/>) so the daemon mines its own Quark genesis on first
/// start. The result carries an empty genesis dictionary; the real constants are emitted by the daemon
/// on the build box (read the <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>Phore is an OLD PIVX fork (pre-<c>CreateGenesisBlock</c> helper), so its chainparams differ
/// from the modern PIVX base in ways the patches account for:
/// <list type="bullet">
/// <item><b>Inline genesis construction.</b> There is no <c>CreateGenesisBlock(...)</c> convenience
/// call: the genesis coinbase tx is built inline in <c>CMainParams</c> and the block fields are set
/// field-by-field (<c>genesis.nTime</c>/<c>genesis.nBits</c>/<c>genesis.nNonce</c>). So the recipe's
/// nTime is applied to the per-class <c>genesis.nTime</c> assignment, the nonce slot is zeroed (the
/// self-mining loop increments it), and nBits is applied where each class sets it.</item>
/// <item><b>Inheritance chain.</b> THREE re-identified networks: <c>CMainParams</c>,
/// <c>CTestNetParams : public CMainParams</c>, <c>CRegTestParams : public CTestNetParams</c> (a fourth
/// <c>CUnitTestParams</c> exists but is never selected by our flows and has no literal genesis assert,
/// so it is left untouched). Because of the inheritance, the genesis coinbase tx + <c>pszTimestamp</c>
/// are built ONCE in <c>CMainParams</c>; testnet only re-sets <c>nTime</c>/<c>nNonce</c> and re-asserts;
/// regtest re-sets <c>nTime</c>/<c>nBits</c>/<c>nNonce</c> and re-asserts. Each class carries its own
/// <c>assert(hashGenesisBlock == uint256("0x..."))</c> (3 in total); the single merkle assert lives in
/// <c>CMainParams</c>.</item>
/// <item><b>Old assert + legacy uint256 API.</b> Phore writes the OLD <c>assert(hashGenesisBlock ==
/// uint256("0x..."))</c> form (bare member, no <c>S</c> suffix) and is a transitional tree where
/// <c>base_uint</c>/<c>uint_error</c> live in BOTH <c>uint256.h</c> AND <c>arith_uint256.h</c>. So
/// <see cref="GenesisH0"/> (which targets <c>consensus.hashGenesisBlock == uint256S(...)</c> and emits an
/// <c>arith_uint256</c>/<c>UintToArith256</c> loop needing <c>arith_uint256.h</c>) is NOT used  -  pulling
/// in <c>arith_uint256.h</c> here re-defines <c>uint256.h</c>'s classes (<c>redefinition of 'class
/// uint_error'</c>/<c>'class base_uint&lt;BITS&gt;'</c>). Instead this generator injects its own loop in
/// the legacy <c>uint256::SetCompact</c> form against the bare <c>hashGenesisBlock</c> member, exactly
/// as Phore's own <c>CheckProofOfWork</c> writes the target.</item>
/// <item><b>No genesis output pubkey.</b> The genesis coinbase output is <c>SetEmpty()</c> (like
/// Peercoin), so there is no genesis output pubkey hex to patch  -  <c>spec.Identity.GenesisPubKeyHex</c>
/// is intentionally unused.</item>
/// <item><b>Quote include.</b> Phore uses <c>#include "chainparams.h"</c> (quote form); this generator
/// injects ONLY <c>&lt;cstdio&gt;</c> (for <c>fprintf</c>) after it  -  and deliberately NOT
/// <c>arith_uint256.h</c> (see above).</item>
/// <item><b>base58 form.</b> PIVX-style <c>std::vector&lt;unsigned char&gt;(1, N)</c> (comma + space);
/// inline comments after the line are preserved by the value-only regex.</item>
/// </list>
/// </para>
/// <para><b>PoS neutralisations.</b> Phore pins a height-0 genesis checkpoint
/// <c>map_list_of(0, uint256("...2b1a..."))</c> in ALL THREE <c>Checkpoints::MapCheckpoints</c> in
/// <c>chainparams.cpp</c> (mainnet/testnet/regtest), each pinning block 0 to the original genesis hash;
/// every height-0 entry is dropped so the daemon accepts its differently-mined genesis. The mainnet map
/// is a multi-line chain (height-0 pair has NO <c>0x</c> prefix) and keeps its remaining historical
/// checkpoints; the testnet/regtest maps are single height-0 seeds and become empty
/// <c>Checkpoints::MapCheckpoints()</c> (a bare <c>map_list_of</c> would not compile). All three networks
/// already ship the easy genesis target
/// <c>0x207fffff</c> (testnet inherits mainnet's), so the regtest hard-target lowering quirk does NOT
/// apply. The genesis being Quark (not SHA-256d), the daemon does not hard PoW-check it; the assert is
/// what gates genesis, and the self-mining loop satisfies it (proven on Dash/PIVX). Phore's later PoS
/// activation / zerocoin start heights are left at base defaults  -  those are box-remaining concerns and
/// not required for the daemon to load its mined genesis.</para>
/// </remarks>
public sealed class PhoreMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // The inline genesis coinbase message, built once in CMainParams (one global edit). Phore has no
    // CreateGenesisBlock helper and no genesis output pubkey (the coinbase output is SetEmpty()).
    private const string OrigPszTimestamp = "\"12 September 2017\"";

    // The height-0 stake-modifier checkpoint line. Phore pins it in BOTH the mainnet and testnet
    // checkpoint maps (map_list_of(0, uint256("0x2b1a..."))); removing the height-0 entry from each
    // makes the mined genesis acceptable. Tolerate interior spacing via regex.
    private const string StakeCheckpointGenesisHash =
        "2b1a0f66712aad59ad283662d5b919415a25921ce89511d73019107e380485bf";

    // The line that finalises the genesis hash in EVERY network constructor (occurs exactly 3 times:
    // main/testnet/regtest). It is replaced with a Quark self-mining loop that grinds the nonce until
    // GetHash() meets the compact target, prints the result, then re-sets hashGenesisBlock. The loop
    // references only `genesis` (the in-scope CBlock) and the bare `hashGenesisBlock` member.
    private const string OrigHashGenesisLine = "hashGenesisBlock = genesis.GetHash();";

    // Legacy uint256 target form. Phore is a transitional tree where uint256 ITSELF carries
    // SetCompact/GetCompact and the comparison operators (uint256.h defines base_uint/uint_error), and the
    // base's own CheckProofOfWork uses exactly this pattern:
    //   uint256 bnTarget; bnTarget.SetCompact(nBits, &fNegative, &fOverflow); if (hash > bnTarget) ...
    // So the genesis grind compares genesis.GetHash() (a uint256) directly against a uint256 target  -  NO
    // arith_uint256/UintToArith256 (including arith_uint256.h here re-defines those classes -> redefinition).
    private const string MiningLoop =
        "{ uint256 bnT; bool fN, fO; bnT.SetCompact(genesis.nBits, &fN, &fO); "
        + "while (genesis.GetHash() > bnT) { ++genesis.nNonce; if (genesis.nNonce == 0) { ++genesis.nTime; } } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); hashGenesisBlock = genesis.GetHash(); }";

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Phore;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Phore;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; height-0 stake-modifier checkpoints dropped; Quark genesis self-mining injected"));

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names rebranded (autotools)"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (mined by the daemon on the box)"));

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

        // 1. Shared genesis coinbase message (built once in CMainParams; global, exactly once). There is
        //    no genesis output pubkey to patch (the coinbase output is SetEmpty()).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        // 2. Drop the height-0 genesis checkpoint from EVERY checkpoint map (mainnet + testnet + regtest)
        //    so the daemon accepts its own differently-mined genesis. Do this BEFORE the genesis-mining
        //    injection so these uint256("0x..") checkpoint literals are handled separately from the asserts.
        c = DropHeight0StakeCheckpoints(c);

        // 4. Per-network identity. Phore builds the genesis inline (no CreateGenesisBlock), so each class
        //    is patched for the fields it actually sets:
        //      - CMainParams sets pszTimestamp/nVersion/nTime/nBits/nNonce and asserts hash + merkle.
        //      - CTestNetParams : CMainParams overrides only nTime + nNonce, then re-asserts the hash.
        //      - CRegTestParams : CTestNetParams overrides nTime + nBits + nNonce, then re-asserts.
        c = PatchMain(c, spec.Networks["main"]);
        c = PatchTestnet(c, spec.Networks["testnet"]);
        c = PatchRegtest(c, spec.Networks["regtest"]);

        // 5. Quote-include base: inject the single header the mining loop needs (<cstdio> for fprintf).
        //    Crucially NOT arith_uint256.h  -  that header redefines uint256.h's base_uint/uint_error in this
        //    transitional tree, so this generator uses the LEGACY uint256 mining API instead (see step 6).
        c = EnsureMiningIncludes(c);

        // 6. Let the daemon mine its own Quark genesis for every network. Phore is the OLD PIVX/Dash-0.12
        //    era: it predates the modern `assert(consensus.hashGenesisBlock == uint256S("0x..."))` form
        //    that GenesisH0 targets (and GenesisH0's loop uses arith_uint256/UintToArith256, which can't be
        //    used here without re-including arith_uint256.h -> class redefinition). Instead this generator
        //    injects its own Quark self-mining loop in the LEGACY uint256 form (mirroring Wagerr/MUE):
        //    `hashGenesisBlock = genesis.GetHash();` (3x, one per network) becomes a nonce grind that
        //    compares `genesis.GetHash() > bnT` where `uint256 bnT; bnT.SetCompact(genesis.nBits,&fN,&fO)`  -
        //    exactly Phore's own CheckProofOfWork pattern. The 3 hash asserts and the single merkle assert
        //    (whose pinned values change once the coinbase timestamp is patched) are then dropped. The loop
        //    references only in-scope names (`genesis` + the bare `hashGenesisBlock` member), so no
        //    `consensus` qualifier and no arith header is needed.
        c = InjectGenesisMining(c);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Patches <c>CMainParams</c>: magic bytes, P2P port, the inline genesis <c>nTime</c>/<c>nBits</c>/
    /// <c>nNonce</c> (nonce zeroed for the mining loop), base58 prefixes, bech32 HRP, and (when the
    /// recipe configures seeds) the compiled fixed seeds.
    /// </summary>
    private static string PatchMain(string c, NetworkSpec net)
    {
        const string Region = "class CMainParams";
        c = PatchMagicAndPort(c, Region, [0x91, 0xc4, 0xfd, 0xe9], origPort: 11771, net);

        // Inline genesis fields. CMainParams ships `genesis.nBits = 0x207fffff;;` (a doubled semicolon
        // in the base source)  -  match it exactly. The nonce is zeroed; the self-mining loop grinds it.
        c = PatchSetEngine.ReplaceInRegion(c, Region, "genesis.nTime = 1505224800;",
            $"genesis.nTime = {net.NTime.ToString(CultureInfo.InvariantCulture)};");
        c = PatchSetEngine.ReplaceInRegion(c, Region, "genesis.nBits = 0x207fffff;;",
            $"genesis.nBits = {net.NBits};");
        c = PatchSetEngine.ReplaceInRegion(c, Region, "genesis.nNonce = 12345;",
            "genesis.nNonce = 0;");

        c = PatchBase58(c, Region, origPubkey: 55, origScript: 13, origSecret: 212, net);

        // bech32 HRP.
        c = PatchSetEngine.ReplaceInRegion(c, Region, "bech32_hrp = \"ph\";", $"bech32_hrp = \"{net.Bech32Hrp}\";");

        // Seeds: Phore uses convertSeed6(vFixedSeeds, pnSeed6_main, ARRAYLEN(pnSeed6_main)). When the
        // recipe configures seeds, swap the compiled fixed seeds + DNS seeds for the configured ones.
        if (net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, Region,
                "convertSeed6(vFixedSeeds, pnSeed6_main, ARRAYLEN(pnSeed6_main));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: false));
        }

        return c;
    }

    /// <summary>
    /// Patches <c>CTestNetParams : public CMainParams</c>: magic bytes, P2P port, the two genesis fields
    /// it overrides (<c>nTime</c> + <c>nNonce</c>), base58 prefixes, bech32 HRP, and configured seeds.
    /// It inherits mainnet's genesis tx, nVersion and nBits, so those are not re-set here.
    /// </summary>
    private static string PatchTestnet(string c, NetworkSpec net)
    {
        const string Region = "class CTestNetParams";
        c = PatchMagicAndPort(c, Region, [0x47, 0x76, 0x65, 0xba], origPort: 11778, net);

        c = PatchSetEngine.ReplaceInRegion(c, Region, "genesis.nTime = 1505224800;",
            $"genesis.nTime = {net.NTime.ToString(CultureInfo.InvariantCulture)};");
        c = PatchSetEngine.ReplaceInRegion(c, Region, "genesis.nNonce = 12346;",
            "genesis.nNonce = 0;");

        c = PatchBase58(c, Region, origPubkey: 139, origScript: 19, origSecret: 239, net);

        c = PatchSetEngine.ReplaceInRegion(c, Region, "bech32_hrp = \"tp\";", $"bech32_hrp = \"{net.Bech32Hrp}\";");

        if (net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, Region,
                "convertSeed6(vFixedSeeds, pnSeed6_test, ARRAYLEN(pnSeed6_test));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: false));
        }

        return c;
    }

    /// <summary>
    /// Patches <c>CRegTestParams : public CTestNetParams</c>: magic bytes, P2P port and the three genesis
    /// fields it overrides (<c>nTime</c> + <c>nBits</c> + <c>nNonce</c>), plus its bech32 HRP. Regtest
    /// inherits testnet's base58 prefixes and clears its own seeds, so neither is patched here. Note
    /// regtest re-sets <c>nDefaultPort</c> a SECOND time (= 11778) AFTER the inherited assignment, so the
    /// port edit is anchored on the regtest-local literal.
    /// </summary>
    private static string PatchRegtest(string c, NetworkSpec net)
    {
        const string Region = "class CRegTestParams";

        // Magic bytes.
        byte[] origMagic = [0xa2, 0xcf, 0x7e, 0xac];
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, Region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]:x2};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        // P2P port: regtest sets `nDefaultPort = 11778;` inside its own constructor.
        c = PatchSetEngine.ReplaceInRegion(c, Region, "nDefaultPort = 11778;",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // Inline genesis fields (nonce zeroed for the mining loop).
        c = PatchSetEngine.ReplaceInRegion(c, Region, "genesis.nTime = 1505224800;",
            $"genesis.nTime = {net.NTime.ToString(CultureInfo.InvariantCulture)};");
        c = PatchSetEngine.ReplaceInRegion(c, Region, "genesis.nBits = 0x207fffff;",
            $"genesis.nBits = {net.NBits};");
        c = PatchSetEngine.ReplaceInRegion(c, Region, "genesis.nNonce = 12345;",
            "genesis.nNonce = 0;");

        // bech32 HRP.
        c = PatchSetEngine.ReplaceInRegion(c, Region, "bech32_hrp = \"phrt\";", $"bech32_hrp = \"{net.Bech32Hrp}\";");

        return c;
    }

    /// <summary>Patches the four <c>pchMessageStart</c> bytes and <c>nDefaultPort</c> in a region.</summary>
    private static string PatchMagicAndPort(string c, string region, byte[] origMagic, int origPort, NetworkSpec net)
    {
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]:x2};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        return c;
    }

    /// <summary>
    /// Patches the three base58 prefixes in a region. Phore writes the PIVX form
    /// <c>std::vector&lt;unsigned char&gt;(1, N)</c> (comma + space); inline comments after the line are
    /// preserved by matching only the value literal via regex.
    /// </summary>
    private static string PatchBase58(string c, string region, int origPubkey, int origScript, int origSecret, NetworkSpec net)
    {
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, {net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, {net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, {net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Unused params guard for the original values (kept in the signature for readability/asserts).
        _ = (origPubkey, origScript, origSecret);
        return c;
    }

    /// <summary>
    /// Removes the height-0 genesis checkpoint from EVERY Phore checkpoint map so the daemon accepts its
    /// own differently-mined genesis. The height-0 entry pins block 0's hash to Phore's original genesis
    /// (<c>2b1a...</c>); a self-mined genesis has a different hash, so <c>Checkpoints::CheckBlock(0, ...)</c>
    /// would otherwise reject it. The entry appears in THREE maps with TWO literal shapes:
    /// <list type="bullet">
    /// <item><b>mainnet</b>  -  a multi-line <c>map_list_of</c> chain whose first pair is
    /// <c>(      0, uint256("2b1a..."))</c> (NO <c>0x</c> prefix, opener on its own line); only the
    /// height-0 pair is stripped, leaving the remaining (1000, ...) historical checkpoints intact and the
    /// chain valid.</item>
    /// <item><b>testnet</b> and <b>regtest</b>  -  single-line
    /// <c>boost::assign::map_list_of(0, uint256("0x2b1a..."))</c> seeds with NO other entries. These are
    /// replaced with an empty <c>Checkpoints::MapCheckpoints()</c> (NOT a bare <c>map_list_of</c>, which is
    /// an unresolved overloaded function and would not convert to <c>MapCheckpoints</c>  -  that was the
    /// "conversion from '&lt;unresolved overloaded function type&gt;'" compile error).</item>
    /// </list>
    /// </summary>
    private static string DropHeight0StakeCheckpoints(string c)
    {
        // testnet + regtest: single-line seeds with NO other entries. The 0x-prefixed height-0 pair is the
        // WHOLE map, so replace the entire `map_list_of(0, uint256("0x2b1a..."))` with an empty map literal.
        var seedRx = new Regex(
            @"boost::assign::map_list_of\(\s*0,\s*uint256\(""0x" + StakeCheckpointGenesisHash + @"""\)\)",
            RegexOptions.None, TimeSpan.FromSeconds(5));
        MatchCollection seeds = seedRx.Matches(c);
        if (seeds.Count != 2)
        {
            throw new PatchAnchorException(
                $"expected exactly two single-line height-0 checkpoint seeds (testnet+regtest) in {ChainParamsRel}, found {seeds.Count}");
        }

        c = seedRx.Replace(c, "Checkpoints::MapCheckpoints()");

        // mainnet: multi-line chain. Strip ONLY the height-0 pair `(      0, uint256("2b1a..."))` (no 0x),
        // leaving `map_list_of` joined to the following `(1000, ...)` pair so the chain stays valid.
        var mainRx = new Regex(
            @"\(\s*0,\s*uint256\(""" + StakeCheckpointGenesisHash + @"""\)\)",
            RegexOptions.None, TimeSpan.FromSeconds(5));
        MatchCollection mainHits = mainRx.Matches(c);
        if (mainHits.Count != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one multi-line height-0 checkpoint pair (mainnet) in {ChainParamsRel}, found {mainHits.Count}");
        }

        return mainRx.Replace(c, string.Empty);
    }

    /// <summary>
    /// Injects the Quark self-mining loop for every network in the LEGACY uint256 form. Phore predates the
    /// modern <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> form (and its
    /// arith_uint256-based loop), so <see cref="GenesisH0"/> is NOT used. Each network constructor
    /// finalises the genesis with <c>hashGenesisBlock = genesis.GetHash();</c> (exactly 3 occurrences:
    /// main/testnet/regtest); each is replaced with a nonce grind that meets the compact target via
    /// <c>uint256::SetCompact</c>, prints <c>GENESISMINE ...</c> on stderr, and re-sets the bare
    /// <c>hashGenesisBlock</c> member. The 3 old-form <c>assert(hashGenesisBlock == uint256("0x..."))</c>
    /// asserts and the single <c>assert(genesis.hashMerkleRoot == uint256("0x..."))</c> are then dropped,
    /// because patching the coinbase timestamp changes both hashes.
    /// </summary>
    private static string InjectGenesisMining(string c)
    {
        // Replace the three hashGenesisBlock finalisation lines with the mining loop.
        var hashRx = new Regex(@"hashGenesisBlock = genesis\.GetHash\(\);", RegexOptions.None, TimeSpan.FromSeconds(5));
        int hashCount = hashRx.Count(c);
        if (hashCount != 3)
        {
            throw new InvalidOperationException(
                $"expected exactly 3 `{OrigHashGenesisLine}` lines (main/testnet/regtest), found {hashCount}  -  wrong base or already patched.");
        }

        c = hashRx.Replace(c, MiningLoop);

        // Drop the genesis-hash asserts (old uint256("0x...") form), one per network (3).
        var hashAssertRx = new Regex(
            @"[ \t]*assert\(hashGenesisBlock == uint256\(""0x[0-9a-fA-F]+""\)\);\r?\n",
            RegexOptions.None, TimeSpan.FromSeconds(5));
        int assertCount = hashAssertRx.Count(c);
        if (assertCount != 3)
        {
            throw new InvalidOperationException(
                $"expected exactly 3 `assert(hashGenesisBlock == uint256(\"0x...\"))` lines, found {assertCount}  -  wrong base or already patched.");
        }

        c = hashAssertRx.Replace(c, string.Empty);

        // Drop the single merkle assert (only CMainParams carries it; the merkle root changes with the
        // patched coinbase).
        var merkleAssertRx = new Regex(
            @"[ \t]*assert\(genesis\.hashMerkleRoot == uint256\(""0x[0-9a-fA-F]+""\)\);\r?\n",
            RegexOptions.None, TimeSpan.FromSeconds(5));
        c = merkleAssertRx.Replace(c, string.Empty);

        return c;
    }

    /// <summary>
    /// Injects the single header the self-mining loop needs (<c>&lt;cstdio&gt;</c> for <c>fprintf</c>)
    /// after Phore's quote-form <c>#include "chainparams.h"</c>. Crucially this base must <b>NOT</b> add
    /// <c>arith_uint256.h</c>: Phore is an old PIVX/Dash-0.12-era transitional tree where
    /// <c>base_uint</c>/<c>uint_error</c> are defined in BOTH <c>uint256.h</c> (already reachable via
    /// <c>chainparams.h</c>) AND <c>arith_uint256.h</c>, so including the latter triggers
    /// <c>redefinition of 'class uint_error'</c> / <c>redefinition of 'class base_uint&lt;BITS&gt;'</c>.
    /// The compact-target API lives directly on <c>uint256</c> here
    /// (<c>uint256::SetCompact(uint32_t, bool*, bool*)</c> plus the comparison operators), exactly as the
    /// base's own <c>CheckProofOfWork</c> uses it, so the mining loop needs no extra arithmetic header at
    /// all (mirrors <see cref="WagerrMasternodeGenerator"/> / <see cref="MonetaryUnitMasternodeGenerator"/>).
    /// </summary>
    private static string EnsureMiningIncludes(string c)
    {
        if (c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include \"chainparams.h\"",
            "#include \"chainparams.h\"\n#include <cstdio>");
    }

    /// <summary>
    /// Renames the autotools program triple (<c>phored</c>/<c>phore-cli</c>/<c>phore-tx</c>) to the coin
    /// branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c> entries  -  where
    /// <c>phore-cli</c> and <c>phore-tx</c> share one <c>+=</c> line  -  and every per-program automake
    /// variable, e.g. <c>phored_SOURCES</c>, <c>phore_cli_LDADD</c>). The <c>.cpp</c>/<c>.rc</c> source
    /// filenames are deliberately left unchanged; autotools still drives the renamed programs from them.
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
        m = MakefileProgramRenamer.Rename(m, "phore", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "quark",
            ["note"] = "Genesis is mined by the daemon on first start (legacy-uint256 self-mining loop). "
                + "Phore's genesis header (nVersion < 4) hashes with Quark (HashQuark), which cannot be "
                + "mined in C#, so the daemon grinds nNonce until its own GetHash() satisfies the genesis "
                + "assert. Read the GENESISMINE line from stderr and pin the printed hash.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "quark",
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
        sb.Append("Generated by Forge from Phore ").Append(spec.BaseVersion)
            .Append("  -  PIVX-lineage masternode + zerocoin PoS coin, genesis PoW algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (Quark `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Phore has THREE re-identified networks (main/testnet/regtest; a fourth unittest class");
        sb.AppendLine("is left untouched). The genesis coinbase output is empty, so there is no genesis output");
        sb.AppendLine("pubkey to brand. The height-0 stake-modifier checkpoints (mainnet + testnet maps) are");
        sb.AppendLine("dropped so the daemon accepts its own mined genesis.");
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
