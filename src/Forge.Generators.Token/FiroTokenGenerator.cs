using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Token;

/// <summary>
/// Generates a Firo clone. Firo is a privacy coin (Lelantus/Spark zk) forked from a very old
/// Bitcoin/Zcoin lineage: chain parameters live in <c>src/chainparams.cpp</c>, asserts use the
/// classic <c>uint256S("0x...")</c> form, the build is CMake-only, and there are FOUR networks
/// (main/testnet/<b>devnet</b>/regtest). Crucially the genesis block <i>predates</i> the MTP and
/// FiroPoW epochs: <c>CBlockHeader::GetHash()</c> is plain SHA-256d, and the MTP/FiroPoW dispatch in
/// <c>primitives/block.cpp</c> only kicks in for <c>nTime &gt; ZC_GENESIS_BLOCK_TIME</c>. The genesis
/// is constructed with <c>nTime == ZC_GENESIS_BLOCK_TIME</c> (a compile-time constant in
/// <c>src/firo_params.h</c>), so its hash stays SHA-256d. That means the daemon can mine its own
/// genesis the GenesisH0 way  -  grinding <c>genesis.GetHash()</c>  -  exactly as for a SHA-256d base.
/// </summary>
/// <remarks>
/// <para>Genesis nTime is deliberately left at <c>ZC_GENESIS_BLOCK_TIME</c> (not taken from the
/// recipe): raising it past the constant would flip <c>GetHash()</c> onto the MTP/FiroPoW path and
/// the daemon could no longer mine the genesis with a 32-bit nonce. The recipe's per-network nTime is
/// recorded in <c>genesis-mining.json</c> for documentation only.</para>
/// <para>Genesis asserts come in two textual shapes here: mainnet's are single-line; testnet and
/// devnet wrap the <c>uint256S(...)</c> argument onto a second line. Both shapes (hash + merkle) are
/// neutralised. Every uncommented <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> is
/// rewritten into a SHA-256d nonce-grind loop that re-pins <c>consensus.hashGenesisBlock</c>; every
/// <c>assert(genesis.hashMerkleRoot == uint256S("0x..."))</c> is dropped (the new coinbase shifts the
/// merkle root). Regtest carries no genesis-hash assert (only <c>hashGenesisBlock = genesis.GetHash()</c>)
/// so it needs no grind. The mainnet height-0 checkpoint pins the OLD genesis hash, so it is cleared;
/// testnet/devnet/regtest height-0 checkpoints are already the empty/Bitcoin sentinel. Per-network
/// <c>nMinimumChainWork</c>/<c>defaultAssumeValid</c> on the live networks are zeroed so a fresh chain
/// validates.</para>
/// <para>Firo's genesis output script is an empty <c>CScript()</c> (no embedded pubkey), so unlike the
/// Ravencoin lineage there is no genesis output pubkey to rewrite; the recipe's genesisPubKeyHex is
/// accepted for schema parity but not used. Binary renaming (CMake targets) is intentionally not done
/// here: the regtest genesis proof builds the stock <c>firod</c>/<c>firo-cli</c> targets. Branding the
/// CMake executables is a follow-up.</para>
/// </remarks>
public sealed class FiroTokenGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";

    private const string OrigPszTimestamp =
        "\"Times 2014/10/31 Maine Judge Says Nurse Must Follow Ebola Quarantine for Now\"";

    // The SHA-256d nonce-grind that replaces a `assert(consensus.hashGenesisBlock == uint256S("0x..."));`.
    // Grinds genesis.GetHash() (SHA-256d for a genesis whose nTime == ZC_GENESIS_BLOCK_TIME), prints the
    // result, and re-pins the hash. References only `genesis`/`consensus`, in scope in every network body.
    private const string MiningLoop =
        "{ arith_uint256 bnT; bool fN, fO; bnT.SetCompact(genesis.nBits, &fN, &fO); "
        + "while (UintToArith256(genesis.GetHash()) > bnT) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); consensus.hashGenesisBlock = genesis.GetHash(); }";

    public CoinFamily Family => CoinFamily.Token;

    public BaseChain Base => BaseChain.Firo;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Firo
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + daemon-mined SHA-256d genesis (classic Zcoin/uint256S layout, 4 networks)"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (sha256d, daemon-mined; nTime pinned to ZC_GENESIS_BLOCK_TIME)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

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

        // 1. Genesis coinbase message (global, once). Firo has no genesis output pubkey to rewrite
        //    (genesisOutputScript is an empty CScript()).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network chain identity (region-scoped; regex is anchor-value-independent). Firo has no
        //    bech32 HRP in chainparams (Spark addressing is separate), so none is patched. DevNet keeps
        //    its base identity (the recipe carries three networks) but its genesis asserts are still
        //    neutralised globally below.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward);
        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward);
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward);

        // 3. Genesis. Drop every merkle assert and rewrite every hashGenesisBlock assert into the
        //    SHA-256d grind. Both single-line (mainnet) and the two-line wrapped form (testnet/devnet)
        //    are matched with a whitespace-tolerant pattern.
        c = Regex.Replace(c,
            "assert\\(genesis\\.hashMerkleRoot ==\\s*uint256S\\(\"0x[0-9a-fA-F]+\"\\)\\);",
            "/* merkle assert removed for fresh-chain genesis */",
            RegexOptions.Singleline);

        int grinds = 0;
        c = Regex.Replace(c,
            "assert\\(consensus\\.hashGenesisBlock ==\\s*uint256S\\(\"0x[0-9a-fA-F]+\"\\)\\);",
            _ => { grinds++; return MiningLoop.Replace("$", "$$"); },
            RegexOptions.Singleline);
        if (grinds == 0)
        {
            throw new PatchAnchorException(
                "no `assert(consensus.hashGenesisBlock == uint256S(\"0x...\"))` found  -  wrong base or already patched.");
        }

        // 4. Clear the mainnet height-0 checkpoint that pins the OLD genesis hash (it would reject the
        //    freshly mined genesis). The other networks' height-0 checkpoints are the empty/Bitcoin
        //    sentinel ("0x" / Bitcoin's regtest hash) and are harmless.
        c = c.Replace(
            "(0, uint256S(\"0xf11046292ff76af48b66de6f1a210c09825d2ab4f56975ec507766ebf9c9f443\"))",
            "(0, uint256S(\"0x\"))",
            StringComparison.Ordinal);

        // 5. Zero the assumed-valid / minimum-chain-work hashes on the live networks (a fresh chain has
        //    neither). These carry a quirky trailing space in the base text; match value-independently.
        c = Regex.Replace(c,
            "consensus\\.defaultAssumeValid = uint256S\\(\"[0-9a-fA-F ]+\"\\);",
            "consensus.defaultAssumeValid = uint256S(\"0x00\");");
        c = Regex.Replace(c,
            "consensus\\.nMinimumChainWork = uint256S\\(\"0x0000[0-9a-fA-F]+\"\\);",
            "consensus.nMinimumChainWork = uint256S(\"0x00\");");

        // 6. <cstdio> for fprintf in the grind loop. Firo's chainparams.cpp already includes
        //    "arith_uint256.h" and uses the quote include form for chainparams.h.
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "#include \"chainparams.h\"",
                "#include \"chainparams.h\"\n#include <cstdio>");
        }

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(string c, string region, NetworkSpec net, long reward)
    {
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $"pchMessageStart\\[{i}\\] = 0x[0-9a-fA-F]{{2}};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "nDefaultPort = \\d+;",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // Firo's base58 form is `std::vector < unsigned char > (1, NN)` (spaces around the angle
        // brackets, comma-space before the value).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "base58Prefixes\\[PUBKEY_ADDRESS\\] = std::vector < unsigned char > \\(1, \\d+\\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector < unsigned char > (1, {net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "base58Prefixes\\[SCRIPT_ADDRESS\\] = std::vector < unsigned char > \\(1, \\d+\\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector < unsigned char > (1, {net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "base58Prefixes\\[SECRET_KEY\\] = std::vector < unsigned char > \\(1, \\d+\\);",
            $"base58Prefixes[SECRET_KEY] = std::vector < unsigned char > (1, {net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Block reward inside this network's CreateGenesisBlock(...) call. The base reward is `0 * COIN`
        // for every network (Firo's genesis is unspendable), so only rewrite when the recipe asks for a
        // non-zero genesis reward; otherwise leave `0 * COIN` intact.
        if (reward != 0)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                "(genesis = CreateGenesisBlock\\([^;]*?, )0 \\* COIN(, extraNonce\\);)",
                $"${{1}}{reward.ToString(CultureInfo.InvariantCulture)}${{2}}");
        }

        return c;
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            root[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "sha256d",
                ["minedBy"] = "daemon",
                ["genesisNTime"] = "ZC_GENESIS_BLOCK_TIME (pinned; recipe nTime is documentation only)",
            };
        }

        string json = root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outRoot, "genesis-mining.json"), json + Environment.NewLine);
    }

    private static void WriteCoinMd(CoinSpec spec, string outRoot)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(spec.Identity.Name).Append(" (").Append(spec.Identity.Ticker).AppendLine(")");
        sb.AppendLine();
        sb.Append("Generated by Forge from Firo (classic Zcoin lineage / CMake), algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is mined by the daemon on first start (SHA-256d `GetHash()`); the genesis nTime is");
        sb.AppendLine("pinned to `ZC_GENESIS_BLOCK_TIME`, which keeps it on the SHA-256d path (MTP/FiroPoW activate later).");
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            sb.Append("## ").AppendLine(network);
            sb.Append("- nTime (doc): ").Append(net.NTime.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- nBits: ").AppendLine(net.NBits);
            sb.Append("- magic: ").Append(net.MagicBytes)
                .Append(", p2p port: ").Append(net.P2pPort.ToString(CultureInfo.InvariantCulture))
                .Append(", rpc port: ").Append(net.RpcPort.ToString(CultureInfo.InvariantCulture)).AppendLine();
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
            // Skip VCS and the CMake out-of-source build dir: a stale build/ carries a CMakeCache.txt
            // pinned to the base tree path, which breaks configure in the output.
            if (string.Equals(dir.Name, ".git", StringComparison.Ordinal)
                || string.Equals(dir.Name, "build", StringComparison.Ordinal))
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
