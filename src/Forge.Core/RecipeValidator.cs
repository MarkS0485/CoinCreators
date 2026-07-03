using System.Globalization;

namespace Forge.Core;

/// <summary>Validates a <see cref="CoinSpec"/> before generation, returning structured diagnostics.</summary>
public static class RecipeValidator
{
    /// <summary>Returns all problems found; an empty list means the recipe is valid.</summary>
    public static IReadOnlyList<Diagnostic> Validate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var issues = new List<Diagnostic>();

        if (string.IsNullOrWhiteSpace(spec.Identity.Name))
        {
            issues.Add(Diagnostic.Error("identity.name", "coin name is required"));
        }

        if (string.IsNullOrWhiteSpace(spec.Identity.PszTimestamp))
        {
            issues.Add(Diagnostic.Error("identity.pszTimestamp", "genesis coinbase message is required"));
        }

        ValidatePubKey(spec.Identity.GenesisPubKeyHex, issues);

        if (spec.GenesisRewardSatoshis <= 0)
        {
            issues.Add(Diagnostic.Error("genesisRewardSatoshis", "reward must be positive"));
        }

        foreach (string required in CoinSpec.NetworkOrder)
        {
            if (!spec.Networks.ContainsKey(required))
            {
                issues.Add(Diagnostic.Error("networks", $"missing required network '{required}'"));
            }
        }

        foreach ((string name, NetworkSpec net) in spec.Networks)
        {
            ValidateNetwork(name, net, issues);
        }

        ValidateBranding(spec.Branding, issues);
        ValidateKnobs(spec, issues);

        return issues;
    }

    /// <summary>Validates the optional economics/difficulty/checkpointing/lottery knobs. Each is a no-op
    /// when null; present values must be sane. Per-base support is enforced by the generators, not here.</summary>
    private static void ValidateKnobs(CoinSpec spec, List<Diagnostic> issues)
    {
        if (spec.Economics is { } e)
        {
            if (e.BlockTargetSpacingSeconds is <= 0)
            {
                issues.Add(Diagnostic.Error("economics.blockTargetSpacingSeconds", "must be positive"));
            }

            if (e.SubsidyHalvingIntervalBlocks is <= 0)
            {
                issues.Add(Diagnostic.Error("economics.subsidyHalvingIntervalBlocks", "must be positive"));
            }

            if (e.InitialBlockRewardSatoshis is <= 0)
            {
                issues.Add(Diagnostic.Error("economics.initialBlockRewardSatoshis", "must be positive"));
            }

            if (e.MaxMoneySatoshis is <= 0)
            {
                issues.Add(Diagnostic.Error("economics.maxMoneySatoshis", "must be positive"));
            }
        }

        if (spec.Difficulty is { PowTargetTimespanSeconds: <= 0 })
        {
            issues.Add(Diagnostic.Error("difficulty.powTargetTimespanSeconds", "must be positive"));
        }

        if (spec.Checkpointing is { } c)
        {
            if (c.MaxReorgDepth is <= 0)
            {
                issues.Add(Diagnostic.Error("checkpointing.maxReorgDepth", "must be positive"));
            }

            foreach (CheckpointSpec cp in c.Static)
            {
                if (cp.Height < 0 || cp.Hash.Length != 64 || !IsHex(cp.Hash))
                {
                    issues.Add(Diagnostic.Error(
                        "checkpointing.static", $"checkpoint at height {cp.Height} needs height >= 0 and a 64-hex-char hash"));
                }
            }
        }

        if (spec.Rewards?.Lottery is { Enabled: true } lot)
        {
            if (lot.OneIn <= 0)
            {
                issues.Add(Diagnostic.Error("rewards.lottery.oneIn", "must be positive"));
            }

            if (lot.BonusMultiplier <= 1)
            {
                issues.Add(Diagnostic.Error("rewards.lottery.bonusMultiplier", "must be greater than 1"));
            }
        }

        if (spec.Masternode?.RewardSplit is { } rs)
        {
            ValidateRewardSplit(spec, rs, issues);
        }
    }

    /// <summary>Validates the masternode reward split: Dash-only, each percentage in 0..100, and the
    /// three percentages summing to exactly 100. The -1 sentinel (a missing field from the loader)
    /// is caught by the per-field range check.</summary>
    private static void ValidateRewardSplit(CoinSpec spec, RewardSplitSpec rs, List<Diagnostic> issues)
    {
        if (spec.Base != BaseChain.Dash)
        {
            issues.Add(Diagnostic.Error(
                "masternode.rewardSplit", "masternode reward split is only supported for the Dash base"));
        }

        bool inRange = true;
        if (rs.MinerPercent is < 0 or > 100)
        {
            issues.Add(Diagnostic.Error("masternode.rewardSplit.minerPercent", "must be in range (0..100)"));
            inRange = false;
        }

        if (rs.GovernancePercent is < 0 or > 100)
        {
            issues.Add(Diagnostic.Error("masternode.rewardSplit.governancePercent", "must be in range (0..100)"));
            inRange = false;
        }

        if (rs.MasternodePercent is < 0 or > 100)
        {
            issues.Add(Diagnostic.Error("masternode.rewardSplit.masternodePercent", "must be in range (0..100)"));
            inRange = false;
        }

        // Only check the sum once every field is individually in range, so a sentinel/out-of-range
        // value yields the precise per-field error rather than a confusing sum message.
        if (inRange)
        {
            int sum = rs.MinerPercent + rs.GovernancePercent + rs.MasternodePercent;
            if (sum != 100)
            {
                issues.Add(Diagnostic.Error(
                    "masternode.rewardSplit",
                    $"minerPercent + governancePercent + masternodePercent must sum to 100 (got {sum.ToString(CultureInfo.InvariantCulture)})"));
            }
        }
    }

    private static void ValidateBranding(BrandingSpec? branding, List<Diagnostic> issues)
    {
        if (branding is null)
        {
            return;
        }

        if (branding.BinaryName is not null)
        {
            if (string.IsNullOrWhiteSpace(branding.BinaryName))
            {
                issues.Add(Diagnostic.Error("branding.binaryName", "must be non-empty"));
            }
            else if (!IsBinaryStem(branding.BinaryName))
            {
                issues.Add(Diagnostic.Error(
                    "branding.binaryName",
                    "must be lowercase alphanumeric (a-z, 0-9) with optional internal hyphens (e.g. mooncoin-masternode); no leading/trailing or doubled hyphens"));
            }
        }

        if (branding.ConfFileName is not null && string.IsNullOrWhiteSpace(branding.ConfFileName))
        {
            issues.Add(Diagnostic.Error("branding.confFileName", "must be non-empty"));
        }
    }

    /// <summary>
    /// A valid binary stem: lowercase alphanumeric with optional <i>internal</i> single hyphens
    /// (e.g. <c>mooncoin-masternode</c>). Hyphens are autotools-safe  -  automake canonicalises the
    /// program name's hyphens to underscores for its per-program variables, which
    /// <see cref="Forge.Generators.Common.MakefileProgramRenamer"/> mirrors. Rejected: a leading
    /// or trailing hyphen, and doubled hyphens, which would yield malformed program/variable names.
    /// </summary>
    private static bool IsBinaryStem(string s)
    {
        if (s.Length == 0 || s[0] == '-' || s[^1] == '-')
        {
            return false;
        }

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '-')
            {
                if (s[i - 1] == '-')
                {
                    return false; // doubled hyphen
                }

                continue;
            }

            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9')))
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidatePubKey(string hex, List<Diagnostic> issues)
    {
        if (hex.Length != 130 || !hex.StartsWith("04", StringComparison.OrdinalIgnoreCase) || !IsHex(hex))
        {
            issues.Add(Diagnostic.Error(
                "identity.genesisPubKeyHex",
                "must be a 130-hex-char uncompressed public key starting with '04'"));
        }
    }

    private static void ValidateNetwork(string name, NetworkSpec net, List<Diagnostic> issues)
    {
        if (!TryParseHexUInt(net.NBits, out _))
        {
            issues.Add(Diagnostic.Error($"networks.{name}.nBits", $"'{net.NBits}' is not a valid 0x hex compact target"));
        }

        if (net.MagicBytes.Length != 8 || !IsHex(net.MagicBytes))
        {
            issues.Add(Diagnostic.Error($"networks.{name}.magicBytes", "must be exactly 8 hex characters (4 bytes)"));
        }

        ValidatePort($"networks.{name}.p2pPort", net.P2pPort, issues);
        ValidatePort($"networks.{name}.rpcPort", net.RpcPort, issues);

        ValidatePrefix($"networks.{name}.pubkeyAddressPrefix", net.PubkeyAddressPrefix, issues);
        ValidatePrefix($"networks.{name}.scriptAddressPrefix", net.ScriptAddressPrefix, issues);
        ValidatePrefix($"networks.{name}.secretKeyPrefix", net.SecretKeyPrefix, issues);

        // bech32 HRP is optional: SegWit-style bases (Bitcoin) set it; others (Dash, Ravencoin)
        // have no bech32. When present the generator uses it; when empty it is skipped.

        ValidateSeeds(name, net.Seeds, issues);
    }

    /// <summary>Validates optional seed nodes. Each is a host or host:port (IPv4 or DNS name);
    /// when present the host must be non-empty and any explicit port in range.</summary>
    private static void ValidateSeeds(string name, IReadOnlyList<string> seeds, List<Diagnostic> issues)
    {
        for (int i = 0; i < seeds.Count; i++)
        {
            string seed = seeds[i];
            string code = $"networks.{name}.seedNodes[{i}]";
            if (string.IsNullOrWhiteSpace(seed))
            {
                issues.Add(Diagnostic.Error(code, "seed node must be a non-empty host or host:port"));
                continue;
            }

            // Treat a trailing ":<digits>" as an explicit port (IPv4/DNS host:port). Bare IPv6 has
            // no port here, so only split when the tail is all digits.
            string host = seed;
            int colon = seed.LastIndexOf(':');
            if (colon > 0 && colon < seed.Length - 1 && seed.AsSpan(colon + 1).IndexOfAnyExceptInRange('0', '9') < 0)
            {
                host = seed[..colon];
                if (!int.TryParse(seed[(colon + 1)..], out int port) || port is < 1 or > 65535)
                {
                    issues.Add(Diagnostic.Error(code, $"seed node port in '{seed}' is out of range (1..65535)"));
                }
            }

            if (string.IsNullOrWhiteSpace(host))
            {
                issues.Add(Diagnostic.Error(code, $"seed node '{seed}' has an empty host"));
            }
            else if (!IsSeedHost(host))
            {
                issues.Add(Diagnostic.Error(
                    code, $"seed node host '{host}' may only contain letters, digits, dots and hyphens (IPv4 or DNS name)"));
            }
        }
    }

    /// <summary>A seed host is an IPv4 address or DNS name: letters, digits, dots, hyphens only.
    /// This also guarantees the value is safe to emit verbatim into the generated C++ seed list.</summary>
    private static bool IsSeedHost(string host)
    {
        foreach (char ch in host)
        {
            if (ch is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidatePort(string code, int port, List<Diagnostic> issues)
    {
        if (port is < 1 or > 65535)
        {
            issues.Add(Diagnostic.Error(code, $"port {port} is out of range (1..65535)"));
        }
    }

    private static void ValidatePrefix(string code, int prefix, List<Diagnostic> issues)
    {
        if (prefix is < 0 or > 255)
        {
            issues.Add(Diagnostic.Error(code, $"address prefix {prefix} is out of range (0..255)"));
        }
    }

    private static bool IsHex(string s)
    {
        foreach (char c in s)
        {
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }

        return s.Length > 0;
    }

    private static bool TryParseHexUInt(string value, out uint result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        return uint.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result);
    }
}
