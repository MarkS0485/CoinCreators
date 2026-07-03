using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Pos;

/// <summary>
/// Generates a Veil clone. Veil is a PIVX-lineage privacy coin (RingCT + Zerocoin) whose live PoW is
/// multi-algo (X16RT / ProgPow / RandomX / SHA256d, switched on at <c>nPowUpdateTimestamp</c>). The
/// genesis blocks, however, all predate the multi-algo switch, so each network's genesis is an
/// <b>X16RT</b> block  -  and crucially the block's identity hash <c>GetHash()</c> is plain SHA256d
/// (<c>SerializeHash(header)</c>), exactly as the recon noted.
/// </summary>
/// <remarks>
/// <para><b>Why this generator does NOT use <see cref="GenesisH0"/>.</b> Veil's
/// <c>CreateGenesisBlock</c> helper already contains its own mining loop that grinds
/// <c>GetX16RTPoWHash()</c> (the PoW that the genesis is validated against at runtime  -  see
/// <c>validation.cpp</c> <c>CheckBlockHeader</c>, where a genesis with <c>nTime &lt; PowUpdateTimestamp</c>
/// falls to the X16RT branch). When the coinbase changes, that built-in loop re-grinds a valid X16RT
/// genesis automatically. Injecting a GenesisH0 <c>GetHash()</c> (SHA256d) grind on top would fight the
/// X16RT loop and produce a genesis whose <c>GetHash()</c> meets one target while its X16RT PoW meets a
/// different one  -  the daemon would reject its own genesis. So instead we let the base's built-in X16RT
/// loop self-mine the genesis and simply NEUTRALISE every hard-coded genesis assert.</para>
/// <para><b>Veil's extended-header genesis asserts.</b> Beyond the usual <c>hashGenesisBlock</c> +
/// <c>hashMerkleRoot</c>, Veil's genesis also asserts <c>hashWitnessMerkleRoot</c> and
/// <c>hashVeilData</c> (the RingCT/Zerocoin extended header). All change when the coinbase changes, so
/// ALL of them are dropped per network. The regtest genesis asserts are already commented out in the
/// base, and regtest bypasses PoW entirely (<c>CheckBlockHeader</c> early-returns on regtest), so the
/// regtest genesis is trivially self-mined by the built-in loop at the easy <c>0x207fffff</c> target.</para>
/// <para><b>Mined-hash provenance.</b> A <c>GENESISMINE</c> <c>fprintf</c> is injected immediately after
/// each <c>consensus.hashGenesisBlock = genesis.GetHash();</c> so the daemon prints the freshly-mined
/// genesis hash / merkle / witness / veildata on stderr on first start  -  pin those.</para>
/// <para><b>Other quirks handled:</b> Veil has FOUR network classes (CMainParams, CTestNetParams,
/// CDevNetParams, CRegTestParams). The recipe drives the three MVP networks; the global coinbase edit
/// also changes DevNet's genesis, so DevNet's asserts are dropped by the same global regex even though
/// DevNet is not otherwise reconfigured. Binaries are lowercase <c>veild</c>/<c>veil-cli</c>/
/// <c>veil-tx</c>. The genesis helper is the 5-arg <c>(nTime,nNonce,nBits,nVersion,reward)</c> form with
/// a shared <c>pszTimestamp</c> + genesis output pubkey. Veil's primary HRP is the bech32
/// <c>BASE_ADDRESS</c> (the <c>.assign("bv",&amp;"bv"[2])</c> form). <c>nMinimumChainWork</c> /
/// <c>defaultAssumeValid</c> are zeroed and <c>checkpointData</c> emptied per network so a fresh chain
/// is not gated by unreachable anchors of the original chain.</para>
/// </remarks>
public sealed class VeilPosGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // The shared 5-arg CreateGenesisBlock helper literals (one global edit each).
    private const string OrigPszTimestamp =
        "\"NPR 01/Jan/2019 NASA Probe Sends Pictures Of An Object 4 Billion Miles From The Sun\"";

    private const string OrigGenesisOutputHex =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    private static readonly Regex HashGenesisAssert = new(
        @"[ \t]*assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex MerkleAssert = new(
        @"[ \t]*assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex WitnessMerkleAssert = new(
        @"[ \t]*assert\(genesis\.hashWitnessMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Regex VeilDataAssert = new(
        @"[ \t]*assert\(genesis\.hashVeilData == uint256S\(""0x[0-9a-fA-F]+""\)\);",
        RegexOptions.None, TimeSpan.FromSeconds(5));

    // The GENESISMINE fprintf injected after each `consensus.hashGenesisBlock = genesis.GetHash();`.
    // Veil's built-in X16RT mining loop has already solved the genesis at this point; we just record
    // the resulting identity hash + extended-header hashes so the operator can pin them.
    private const string GenesisGetHashAssign = "consensus.hashGenesisBlock = genesis.GetHash();";

    private const string GenesisMinePrint =
        GenesisGetHashAssign
        + " fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s witness=%s veildata=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str(), genesis.hashWitnessMerkleRoot.ToString().c_str(), "
        + "genesis.hashVeilData.ToString().c_str());";

    private const string ZeroHash =
        "uint256S(\"0x0000000000000000000000000000000000000000000000000000000000000000\")";

    public CoinFamily Family => CoinFamily.Pos;

    public BaseChain Base => BaseChain.Veil;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Veil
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; extended-header genesis asserts dropped; daemon self-mines X16RT genesis (GENESISMINE)"));

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names rebranded (autotools)"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (mined by the daemon on the box)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box (X16RT), so no managed constants are produced.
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

        // Two global edits to the shared 5-arg genesis helper (pszTimestamp + genesis output pubkey).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisOutputHex, spec.Identity.GenesisPubKeyHex);

        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], spec.GenesisRewardSatoshis,
            origGenesisCall: "genesis = CreateGenesisBlock(nTimeStart, nNonce, 0x1e0ffff0, 1, 50 * COIN);",
            origMagic: [0xb6, 0xcf, 0xd0, 0xa3], origPort: 58810,
            origPubkeyPrefix: 70, origScriptPrefix: 5, origSecretPrefix: 128,
            origBech32: "bv");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], spec.GenesisRewardSatoshis,
            origGenesisCall: "genesis = CreateGenesisBlock(nTimeStart, nNonce, 0x1e0ffff0, 1, 50 * COIN);",
            origMagic: [0xa8, 0xd1, 0xa7, 0xc4], origPort: 58811,
            origPubkeyPrefix: 111, origScriptPrefix: 196, origSecretPrefix: 239,
            origBech32: "tv");

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], spec.GenesisRewardSatoshis,
            origGenesisCall: "genesis = CreateGenesisBlock(1597617372, 3962663, 0x207fffff, 1, 50 * COIN);",
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 58821,
            origPubkeyPrefix: 111, origScriptPrefix: 196, origSecretPrefix: 239,
            origBech32: "tv");

        // Neutralise EVERY hard-coded genesis assert across ALL networks (main/testnet/devnet; regtest's
        // are already commented out). The coinbase changed globally, so the genesis hash, merkle root,
        // witness merkle root and veil-data hash all change  -  the built-in X16RT loop re-mines a fresh
        // genesis and we record it via GENESISMINE instead of asserting against a stale literal.
        if (!HashGenesisAssert.IsMatch(c))
        {
            throw new PatchAnchorException(
                "no `assert(consensus.hashGenesisBlock == uint256S(\"0x...\"))` found  -  wrong base or already patched.");
        }

        c = HashGenesisAssert.Replace(c, "        /* genesis hash assert dropped  -  daemon self-mines genesis */");
        c = MerkleAssert.Replace(c, "        /* merkle assert dropped  -  daemon self-mines genesis */");
        c = WitnessMerkleAssert.Replace(c, "        /* witness-merkle assert dropped  -  daemon self-mines genesis */");
        c = VeilDataAssert.Replace(c, "        /* veil-data assert dropped  -  daemon self-mines genesis */");

        // Print the mined genesis (hash + extended-header hashes) after each GetHash() assignment.
        int assignCount = CountOccurrences(c, GenesisGetHashAssign);
        if (assignCount == 0)
        {
            throw new PatchAnchorException(
                "no `consensus.hashGenesisBlock = genesis.GetHash();` found  -  wrong base or already patched.");
        }

        c = c.Replace(GenesisGetHashAssign, GenesisMinePrint, StringComparison.Ordinal);

        // <cstdio> for the GENESISMINE fprintf (Veil includes <chainparams.h> with angle brackets).
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "#include <chainparams.h>",
                "#include <chainparams.h>\n#include <cstdio>");
        }

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        string origGenesisCall, byte[] origMagic, int origPort,
        int origPubkeyPrefix, int origScriptPrefix, int origSecretPrefix,
        string origBech32)
    {
        // Genesis call: 5-arg form. Zero the nonce slot (the base's built-in X16RT loop increments it),
        // apply the recipe nTime/nBits/reward. main+testnet share the same literal text, but
        // ReplaceInRegion scopes the edit so each gets its own value; regtest has its own literal.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {FormatReward(reward)});");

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

        // base58 prefixes (Veil writes `(1,N)` with no space; SECRET_KEY is alignment-padded `=     `).
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{origPubkeyPrefix.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{origScriptPrefix.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{origSecretPrefix.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Primary bech32 HRP (BASE_ADDRESS). The `.assign("hrp", &"hrp"[len])` form: the second arg is a
        // pointer just past the literal's last char, so its index equals the HRP length. Patch only when
        // the recipe supplies a non-empty HRP (regtest/testnet share "tv"; region scoping keeps them
        // distinct). The original BASE_ADDRESS line may carry trailing alignment whitespace, so use a
        // region-scoped regex anchored on the literal.
        if (!string.IsNullOrEmpty(net.Bech32Hrp))
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"bech32Prefixes\[BASE_ADDRESS\]\.assign\(""{Regex.Escape(origBech32)}"",\s*&""{Regex.Escape(origBech32)}""\[\d+\]\);",
                $"bech32Prefixes[BASE_ADDRESS].assign(\"{net.Bech32Hrp}\", &\"{net.Bech32Hrp}\"[{net.Bech32Hrp.Length.ToString(CultureInfo.InvariantCulture)}]);");
        }

        // Zero the minimum chain work + assumevalid so a fresh chain is not gated by unreachable anchors
        // of the original chain. Region-scoped regex (the literals differ per network).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"consensus\.nMinimumChainWork = uint256S\(""0x[0-9a-fA-F]+""\);",
            $"consensus.nMinimumChainWork = {ZeroHash};");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"consensus\.defaultAssumeValid = uint256S\(""0x[0-9a-fA-F]+""\);[^\n]*",
            $"consensus.defaultAssumeValid = {ZeroHash};");

        // Empty the checkpoint map (its anchors point at blocks of the original chain that do not exist
        // on a fresh chain). Region-scoped, non-greedy so it stops at this network's closing `};`.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"checkpointData = \{[\s\S]*?\};",
            "checkpointData = {\n            {\n            }\n        };");

        return c;
    }

    /// <summary>
    /// Renames the autotools program triple (<c>veild</c>/<c>veil-cli</c>/<c>veil-tx</c>) to the coin
    /// branding. The <c>"veil"</c> stem is passed verbatim; <see cref="MakefileProgramRenamer"/> handles
    /// the <c>bin_PROGRAMS</c> entries and the per-program automake variable prefixes. The right-hand
    /// <c>.cpp</c>/<c>.rc</c> source filenames are left unchanged so no files move on disk.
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
        m = MakefileProgramRenamer.Rename(m, "veil", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "sha256d",
            ["note"] = "Genesis identity hash GetHash() is SHA256d, but the genesis PoW is X16RT (its "
                + "nTime predates Veil's multi-algo nPowUpdateTimestamp). Veil's built-in CreateGenesisBlock "
                + "loop self-mines a fresh X16RT genesis when the coinbase changes; all hard-coded genesis "
                + "asserts (hashGenesisBlock + hashMerkleRoot + hashWitnessMerkleRoot + hashVeilData) are "
                + "dropped. Read the GENESISMINE line from stderr on first start and pin the printed hashes. "
                + "Regtest bypasses PoW, so its genesis is mined instantly at the 0x207fffff target.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["powAlgorithm"] = "x16rt",
                ["identityHash"] = "sha256d",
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
        sb.Append("Generated by Forge from Veil ").Append(spec.BaseVersion)
            .Append("  -  PIVX-lineage privacy coin (RingCT + Zerocoin), multi-algo PoW, genesis identity hash `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis identity hash `GetHash()` is SHA256d, but the genesis block's PoW is X16RT");
        sb.AppendLine("(its nTime predates Veil's multi-algo switch). The daemon's built-in `CreateGenesisBlock`");
        sb.AppendLine("loop self-mines a fresh X16RT genesis on the build box when the coinbase changes; all four");
        sb.AppendLine("hard-coded genesis asserts (hashGenesisBlock / hashMerkleRoot / hashWitnessMerkleRoot /");
        sb.AppendLine("hashVeilData) are dropped and a `GENESISMINE` line is printed on stderr  -  pin those hashes.");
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
            if (!string.IsNullOrEmpty(net.Bech32Hrp))
            {
                sb.Append("- bech32 BASE_ADDRESS HRP: ").AppendLine(net.Bech32Hrp);
            }

            sb.AppendLine();
        }

        File.WriteAllText(Path.Combine(outRoot, "COIN.md"), sb.ToString());
    }

    private static string FormatReward(long satoshis) => satoshis.ToString(CultureInfo.InvariantCulture);

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
        {
            count++;
            i += needle.Length;
        }

        return count;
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
