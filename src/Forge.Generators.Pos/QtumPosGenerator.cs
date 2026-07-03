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
/// Generates a Qtum clone. Qtum is a UTXO/account-hybrid chain: PoW for the first ~5000 blocks then
/// PoS, with an embedded EVM. It is built on a MODERN Bitcoin Core kernel layout  -  chain parameters
/// live in <c>src/kernel/chainparams.cpp</c>, asserts use the <c>uint256{"..."}</c> brace-init form, the
/// build is CMake, and there are FIVE networks (main/testnet(v3)/testnet4/signet/regtest). Genesis
/// <c>GetHash()</c> is <b>SHA-256d</b>. This generator patches the chain identity per network and
/// rewrites every genesis assert so the daemon mines a fresh SHA-256d genesis and accepts it on the
/// build box.
/// </summary>
/// <remarks>
/// <para><b>Genesis approach  -  daemon self-mine of SHA-256d (NOT managed C#).</b> Qtum's
/// <c>CreateGenesisBlock</c> sets two EVM fields on the block (<c>hashStateRoot</c>/<c>hashUTXORoot</c>)
/// that the managed <see cref="GenesisMiner"/> does not model, so a C#-mined nonce would not reproduce
/// the daemon's <c>GetHash()</c>. Instead  -  exactly like the Meowcoin cousin, but grinding
/// <c>GetHash()</c> (SHA-256d) rather than <c>GetX16RHash()</c>  -  each
/// <c>assert(consensus.hashGenesisBlock == uint256{"..."})</c> is rewritten into a nonce-grind loop that
/// mines against the network's own <c>nBits</c> and re-pins <c>consensus.hashGenesisBlock</c>. The
/// daemon mines the very hash it then validates, so the proof is self-consistent.</para>
/// <para><b>Every old-genesis reference is neutralised</b> or the daemon aborts at construction:
/// (1) all five hashGenesisBlock asserts -> grind loops; (2) all five merkle asserts dropped (the
/// coinbase pszTimestamp/reward change shifts the merkle root); (3) the genesis hash also appears as a
/// VALUE in <c>script_flag_exceptions.emplace(uint256{"..."}, ...)</c> and <c>BIP34Hash = uint256{"..."}</c>
/// for main/testnet  -  those stale references are zeroed to <c>uint256{}</c>; (4) every
/// <c>checkpointData</c> block (main/testnet/regtest) is cleared to empty (its height-0 entry pins the
/// old genesis and its height&gt;0 entries pin blocks that will never exist on a fresh chain);
/// (5) <c>nMinimumChainWork</c>/<c>defaultAssumeValid</c> are zeroed to <c>uint256{}</c>.</para>
/// <para><b>Identity</b> is patched per network for the three NetworkOrder networks (main/testnet/
/// regtest); testnet4 and signet keep their stock identity (they are not part of the recipe surface)
/// but still get their genesis asserts rewritten so the daemon can construct them. Binary renaming
/// (CMake targets <c>qtumd</c>/<c>qtum-cli</c>) is a follow-up  -  the regtest genesis proof builds the
/// stock targets, as with Meowcoin.</para>
/// </remarks>
public sealed class QtumPosGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/kernel/chainparams.cpp";

    // The 2-arg CreateGenesisBlock convenience overload's pszTimestamp (one global edit). The genesis
    // output pubkey is a ParseHex("<130 hex>") literal (NOT the modern "..."_hex form), patched globally.
    private const string OrigPszTimestamp =
        "\"Sep 02, 2017 Bitcoin breaks $5,000 in latest price frenzy\"";

    // The SHA-256d nonce-grind that replaces a `assert(consensus.hashGenesisBlock == uint256{"..."});`.
    // Grinds GetHash() (Qtum genesis hash == SHA256d of the block header), matching what the daemon
    // validates. References only `genesis`/`consensus`, both in scope at every assert site.
    private const string MiningLoop =
        "{ arith_uint256 bnTarget; bool fNeg, fOver; bnTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetHash()) > bnTarget) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); consensus.hashGenesisBlock = genesis.GetHash(); }";

    public CoinFamily Family => CoinFamily.Pos;

    public BaseChain Base => BaseChain.Qtum;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Qtum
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + daemon-mined SHA-256d genesis (modern Core cmake-kernel layout); all 5-network genesis refs neutralised"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (sha256d, daemon-mined)"));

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

        // 1. Shared genesis-helper literals (global, once each). The genesis output pubkey is a
        //    ParseHex("<130 hex>") literal; match the 130-hex content between the quotes.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = ReplaceOnceRegex(c,
            "ParseHex\\(\"[0-9a-fA-F]{130}\"\\)",
            $"ParseHex(\"{spec.Identity.GenesisPubKeyHex}\")",
            "genesis output pubkey ParseHex");

        long reward = spec.GenesisRewardSatoshis;

        // 2. Per-network chain identity for the three recipe networks (region-scoped). testnet4/signet
        //    keep their stock identity but still get genesis asserts rewritten (step 3, file-global).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward, hasReward: true);
        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward, hasReward: true);
        // Regtest's CreateGenesisBlock uses the same 5-arg form; magic/port/base58/bech32/reward patched.
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward, hasReward: true);

        // 3. GENESIS NEUTRALISATION (file-global, every network)  -  order matters: the merkle/checkpoint/
        //    chainwork value-references must be cleared BEFORE the hash-assert rewrite so the brace-hash
        //    regexes don't double-count the assert hashes.

        // 3a. Stale genesis-hash VALUE references in main/testnet: script_flag_exceptions + BIP34Hash.
        //     These point at the old genesis block; zero them so they don't reference a vanished block.
        c = Regex.Replace(c,
            "uint256\\{\"[0-9a-fA-F]{64}\"\\}, SCRIPT_VERIFY_NONE\\);",
            "uint256{}, SCRIPT_VERIFY_NONE);");
        c = Regex.Replace(c,
            "consensus\\.BIP34Hash = uint256\\{\"[0-9a-fA-F]{64}\"\\};",
            "consensus.BIP34Hash = uint256{};");

        // 3b. nMinimumChainWork / defaultAssumeValid -> zero (main/testnet carry non-zero values; the
        //     other networks already use uint256{}). Drop any trailing "// height" comment too.
        c = Regex.Replace(c,
            "consensus\\.nMinimumChainWork = uint256\\{\"[0-9a-fA-F]{64}\"\\};",
            "consensus.nMinimumChainWork = uint256{};");
        c = Regex.Replace(c,
            "consensus\\.defaultAssumeValid = uint256\\{\"[0-9a-fA-F]{64}\"\\};",
            "consensus.defaultAssumeValid = uint256{};");

        // 3c. Clear every checkpointData block to empty. The height-0 entry pins the old genesis and the
        //     height>0 entries pin blocks that will never exist on a fresh chain. Match the whole
        //     `checkpointData = { { ... } };` initialiser (it only ever contains {height, uint256{...}} pairs).
        c = Regex.Replace(c,
            "checkpointData = \\{\\s*\\{[^;]*?\\}\\s*\\};",
            "checkpointData = {\n            {\n            }\n        };",
            RegexOptions.Singleline);

        // 3d. Drop every merkle assert (the new coinbase changes the merkle root).
        int merkle = Regex.Count(c, "assert\\(genesis\\.hashMerkleRoot == uint256\\{\"[0-9a-fA-F]{64}\"\\}\\);");
        if (merkle == 0)
        {
            throw new PatchAnchorException("no `assert(genesis.hashMerkleRoot == uint256{\"...\"})` found  -  base drifted?");
        }

        c = Regex.Replace(c,
            "assert\\(genesis\\.hashMerkleRoot == uint256\\{\"[0-9a-fA-F]{64}\"\\}\\);",
            "/* merkle assert removed for fresh-chain genesis */");

        // 3e. Rewrite every hashGenesisBlock assert into the SHA-256d grind loop (all five networks).
        int hashAsserts = Regex.Count(c, "assert\\(consensus\\.hashGenesisBlock == uint256\\{\"[0-9a-fA-F]{64}\"\\}\\);");
        if (hashAsserts == 0)
        {
            throw new PatchAnchorException("no `assert(consensus.hashGenesisBlock == uint256{\"...\"})` found  -  base drifted?");
        }

        c = Regex.Replace(c,
            "assert\\(consensus\\.hashGenesisBlock == uint256\\{\"[0-9a-fA-F]{64}\"\\}\\);",
            MiningLoop.Replace("$", "$$"));

        // 4. Headers for the loop: <cstdio> for fprintf. arith_uint256 is already pulled in by the base
        //    (`#include "arith_uint256.h"` in the qtum block, line ~34), so only cstdio may be missing.
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "#include <kernel/chainparams.h>",
                "#include <kernel/chainparams.h>\n#include <cstdio>");
        }

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(string c, string region, NetworkSpec net, long reward, bool hasReward)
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

        // Genesis call: 5-arg form CreateGenesisBlock(nTime, nNonce, nBits, nVersion, <reward> * COIN).
        // Zero the nonce (the grind loop increments it) and apply the recipe nTime/nBits and reward.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "genesis = CreateGenesisBlock\\(\\d+, \\d+, 0x[0-9a-fA-F]+, \\d+, \\d+ \\* COIN\\);",
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {SatToCoinExpr(reward)});");

        return c;
    }

    /// <summary>Renders a satoshi amount as a COIN expression so the base's `* COIN` shape is preserved.</summary>
    private static string SatToCoinExpr(long satoshis)
    {
        const long coin = 100_000_000L;
        return satoshis % coin == 0
            ? $"{(satoshis / coin).ToString(CultureInfo.InvariantCulture)} * COIN"
            : satoshis.ToString(CultureInfo.InvariantCulture);
    }

    private static string ReplaceOnceRegex(string c, string pattern, string replacement, string label)
    {
        var rx = new Regex(pattern);
        int count = rx.Count(c);
        if (count != 1)
        {
            throw new PatchAnchorException($"expected exactly one match for [{label}] in file, found {count}");
        }

        return rx.Replace(c, replacement.Replace("$", "$$"), 1);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "sha256d",
            ["note"] = "Genesis is mined by the daemon on first start (SHA-256d GetHash() grind loop). "
                + "Read the GENESISMINE line from stderr and pin the printed hash. Qtum is PoW only for "
                + "the first ~5000 blocks then PoS; the genesis block is the SHA-256d PoW block. Set "
                + "regtest nBits to 0x207fffff for an instant regtest genesis.",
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
        sb.Append("Generated by Forge from Qtum (modern Bitcoin Core / CMake kernel layout), algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Qtum is a UTXO/account hybrid with an embedded EVM: **PoW for the first ~5000 blocks, then PoS**.");
        sb.AppendLine("Genesis is the SHA-256d PoW block, **mined by the daemon on first start** (`GetHash()` grind);");
        sb.AppendLine("each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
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
                .Append(", secret ").Append(net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture))
                .Append(", bech32 ").Append(net.Bech32Hrp).AppendLine();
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
