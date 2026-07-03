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
/// Generates a Meowcoin asset/token clone. Meowcoin is a Ravencoin fork that has been rebased onto
/// MODERN Bitcoin Core (~v25): chain parameters live in <c>src/kernel/chainparams.cpp</c>, asserts
/// use the <c>uint256{"..."}</c> brace-init form, the build is CMake, and there are four networks
/// (main/test/<b>signet</b>/regtest). Its genesis predates MeowPoW and was mined with a 32-bit nonce,
/// so the block hash is <c>X16R</c> (<c>GetX16RHash()</c>)  -  mineable the same compile-and-mine way
/// as Ravencoin. This generator patches the chain identity and rewrites the genesis asserts so the
/// daemon accepts a freshly self-mined genesis on the build box.
/// </summary>
/// <remarks>
/// <para>Genesis: every network sets activation times before <c>CreateGenesisBlock</c>; regtest
/// already pushes them to the far future (so its block hash is X16R) and comments out the
/// genesis-hash assert, so regtest only needs its merkle assert dropped. Main/testnet assert the
/// genesis hash, so those asserts are rewritten into an X16R nonce-grind loop that re-pins
/// <c>consensus.hashGenesisBlock</c>. All merkle asserts are dropped because the coinbase changes
/// (new <c>pszTimestamp</c>/reward) shift the merkle root. Signet carries no asserts and is left
/// untouched. Genesis <c>nTime</c> must stay below the KawPoW activation so the runtime
/// <c>GetHash()</c> dispatch also yields X16R (the sample recipes use an early 2018 nTime).</para>
/// <para>Binary renaming (CMake targets) is intentionally not done here: the regtest genesis proof
/// builds the stock <c>meowcoind</c> target. Branding the CMake executables is a follow-up.</para>
/// </remarks>
public sealed class MeowcoinTokenGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/kernel/chainparams.cpp";

    private const string OrigPszTimestamp =
        "\"The WSJ 08/28/2022 Investors Ramp Up Bets Against Stock Market\"";

    // The X16R nonce-grind that replaces a `assert(consensus.hashGenesisBlock == uint256{"..."});`.
    // Grinds GetX16RHash() (not GetHash()) so it is independent of the KawPoW/MeowPoW dispatch.
    private const string MiningLoop =
        "{ arith_uint256 bnTarget; bool fNeg, fOver; bnTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetX16RHash()) > bnTarget) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetX16RHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); consensus.hashGenesisBlock = genesis.GetX16RHash(); }";

    public CoinFamily Family => CoinFamily.Token;

    public BaseChain Base => BaseChain.Meowcoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Meowcoin
            && string.Equals(spec.Algorithm, "meowpow", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + daemon-mined X16R genesis (modern Core kernel layout)"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (x16r, daemon-mined)"));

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

        // 1. Shared genesis-helper literals (global, once each). The genesis output pubkey uses the
        //    modern `"<hex>"_hex` literal form; match the hex content between the quotes.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = Regex.Replace(c, "\"[0-9a-fA-F]{130}\"_hex", $"\"{spec.Identity.GenesisPubKeyHex}\"_hex");

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network chain identity (region-scoped; regex is anchor-value-independent).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward);
        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward);
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward);

        // 3. Genesis: drop every merkle assert (coinbase changed) and rewrite each uncommented
        //    genesis-hash assert into the X16R grind loop (matches main/testnet; regtest's is
        //    commented out so it is left to its already-computed GetX16RHash()).
        c = Regex.Replace(c,
            "assert\\(genesis\\.hashMerkleRoot == uint256\\{\"[0-9a-fA-F]+\"\\}\\);",
            "/* merkle assert removed for fresh-chain genesis */");
        c = Regex.Replace(c,
            "assert\\(consensus\\.hashGenesisBlock == uint256\\{\"[0-9a-fA-F]+\"\\}\\);",
            MiningLoop.Replace("$", "$$"));

        // 4. Includes for the loop: <cstdio> for fprintf and <arith_uint256.h> for the target
        //    compare (modern Core uses the angle-bracket include form).
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "#include <kernel/chainparams.h>",
                "#include <kernel/chainparams.h>\n#include <arith_uint256.h>\n#include <cstdio>");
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

        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "base58Prefixes\\[PUBKEY_ADDRESS\\] = std::vector<unsigned char>\\(1,\\d+\\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "base58Prefixes\\[SCRIPT_ADDRESS\\] = std::vector<unsigned char>\\(1,\\d+\\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "base58Prefixes\\[SECRET_KEY\\] =     std::vector<unsigned char>\\(1,\\d+\\);",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "bech32_hrp = \"[^\"]*\";",
            $"bech32_hrp = \"{net.Bech32Hrp}\";");

        // Block reward inside this network's CreateGenesisBlock(...) call (satoshi literal).
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "(genesis = CreateGenesisBlock\\([^;]*?, )5000 \\* COIN(\\);)",
            $"${{1}}{reward.ToString(CultureInfo.InvariantCulture)}${{2}}");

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
                ["algorithm"] = "x16r",
                ["minedBy"] = "daemon",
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
        sb.Append("Generated by Forge from Meowcoin (modern Bitcoin Core / CMake), algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is mined by the daemon on first start (X16R `GetX16RHash()`); MeowPoW activates later by height.");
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
            // Skip VCS and the CMake out-of-source build dir: copying a stale build/ carries a
            // CMakeCache.txt pinned to the base tree path, which breaks configure in the output.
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
