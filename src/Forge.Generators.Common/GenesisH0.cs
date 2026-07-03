using System.Text.RegularExpressions;

namespace Forge.Generators.Common;

/// <summary>
/// The compile-and-mine genesis technique (GenesisH0) for bases whose <c>GetHash()</c> is an
/// exotic PoW algorithm (X11/Quark/X16R) rather than SHA-256d, so a managed C# miner can't match
/// the daemon. Instead of mining in C#, we let the <i>daemon mine its own genesis</i>: every
/// <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> in <c>chainparams.cpp</c> is
/// replaced with a loop that increments the nonce until the block's own <c>GetHash()</c> meets the
/// target, prints the result, and re-sets the hash. Proven on Dash v23.1.3 (X11): the patched
/// daemon mines a fresh genesis and accepts it (regtest best == mined, "Done loading", no abort).
/// </summary>
/// <remarks>
/// Targets the older Bitcoin-derived form <c>uint256S("0x...")</c> used by Dash/PIVX/Ravencoin.
/// (Bitcoin Core v29's SHA-256d path uses the managed <c>GenesisMiner</c> instead.)
/// </remarks>
public static partial class GenesisH0
{
    /// <summary>The C++ mining loop that replaces a genesis-hash assert. References only
    /// <c>genesis</c>/<c>consensus</c>, which exist in every Bitcoin-family chainparams scope.</summary>
    private const string MiningLoop =
        "{ arith_uint256 bnT; bool fN, fO; bnT.SetCompact(genesis.nBits, &fN, &fO); "
        + "while (UintToArith256(genesis.GetHash()) > bnT) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); consensus.hashGenesisBlock = genesis.GetHash(); }";

    [GeneratedRegex(@"assert\(consensus\.hashGenesisBlock == uint256S\(""0x[0-9a-fA-F]+""\)\);")]
    private static partial Regex GenesisHashAssert();

    [GeneratedRegex(@"assert\(genesis\.hashMerkleRoot == uint256S\(""0x[0-9a-fA-F]+""\)\);")]
    private static partial Regex MerkleAssert();

    /// <summary>
    /// Rewrites <c>chainparams.cpp</c> text so the daemon mines its own genesis for every network:
    /// each hashGenesisBlock assert becomes the mining loop; each merkle assert is removed; and
    /// <c>&lt;cstdio&gt;</c> is ensured for <c>fprintf</c>. Returns the patched text.
    /// </summary>
    /// <param name="chainParams">The full chainparams.cpp source.</param>
    /// <param name="loopPreamble">
    /// Optional C++ statement(s) injected at the very start of each mining loop block, before the
    /// nonce search. Used for bases whose <c>GetHash()</c> depends on a global that the constructor
    /// hasn't set yet at the injection point  -  e.g. Ravencoin's <c>nKAWPOWActivationTime</c>, which
    /// must be pushed high so the genesis is mined with X16R (matching how it is validated at runtime).
    /// </param>
    /// <returns>Patched source and the count of mining loops injected (one per network).</returns>
    public static (string Text, int Networks) InjectMiningLoops(string chainParams, string loopPreamble = "")
    {
        ArgumentNullException.ThrowIfNull(chainParams);
        ArgumentNullException.ThrowIfNull(loopPreamble);

        int injected = GenesisHashAssert().Count(chainParams);
        if (injected == 0)
        {
            throw new InvalidOperationException(
                "no `assert(consensus.hashGenesisBlock == uint256S(\"0x...\"))` found  -  wrong base or already patched.");
        }

        // Insert the preamble right after the loop block's opening "{ ".
        string loop = loopPreamble.Length == 0 ? MiningLoop : MiningLoop.Insert(2, loopPreamble + " ");
        string text = GenesisHashAssert().Replace(chainParams, _ => loop);
        text = MerkleAssert().Replace(text, _ => "/* merkle assert removed for mining */");

        if (!text.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            text = text.Replace(
                "#include <chainparams.h>",
                "#include <chainparams.h>\n#include <cstdio>",
                StringComparison.Ordinal);
        }

        // The mining loop uses arith_uint256 / UintToArith256 to compare the block hash against the
        // compact target. Modern bases (Dash/PIVX) already include <arith_uint256.h> in chainparams.cpp,
        // but older autotools forks (e.g. Chaincoin) do not  -  without it the injected loop fails to
        // compile ("'arith_uint256' was not declared"). Ensure it (guarded; no-op when already present).
        if (!text.Contains("#include <arith_uint256.h>", StringComparison.Ordinal))
        {
            text = text.Replace(
                "#include <chainparams.h>",
                "#include <chainparams.h>\n#include <arith_uint256.h>",
                StringComparison.Ordinal);
        }

        return (text, injected);
    }
}
