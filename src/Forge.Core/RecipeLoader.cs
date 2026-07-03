using System.Text.Json;

namespace Forge.Core;

/// <summary>Loads a <c>coincreators-recipe/v1</c> JSON document into a <see cref="CoinSpec"/>.</summary>
public static class RecipeLoader
{
    private static readonly JsonDocumentOptions DocOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Parses recipe JSON text into a <see cref="CoinSpec"/>.</summary>
    public static CoinSpec Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using var doc = JsonDocument.Parse(json, DocOptions);
        JsonElement root = doc.RootElement;

        JsonElement id = root.GetProperty("identity");
        var identity = new CoinIdentity(
            id.GetProperty("name").GetString() ?? "",
            id.GetProperty("ticker").GetString() ?? "",
            id.GetProperty("pszTimestamp").GetString() ?? "",
            id.GetProperty("genesisPubKeyHex").GetString() ?? "");

        var baseChain = Enum.Parse<BaseChain>(root.GetProperty("base").GetString() ?? "Bitcoin", ignoreCase: true);
        string baseVersion = root.TryGetProperty("baseVersion", out JsonElement bv) ? bv.GetString() ?? "" : "";
        string algorithm = root.GetProperty("algorithm").GetString() ?? "";
        long reward = root.GetProperty("genesisRewardSatoshis").GetInt64();

        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty net in root.GetProperty("networks").EnumerateObject())
        {
            JsonElement n = net.Value;
            List<string>? seeds = null;
            if (n.TryGetProperty("seedNodes", out JsonElement sn) && sn.ValueKind == JsonValueKind.Array)
            {
                seeds = [];
                foreach (JsonElement s in sn.EnumerateArray())
                {
                    if (s.ValueKind == JsonValueKind.String)
                    {
                        seeds.Add(s.GetString() ?? "");
                    }
                }
            }

            networks[net.Name] = new NetworkSpec(
                n.GetProperty("nTime").GetUInt32(),
                n.GetProperty("nBits").GetString() ?? "",
                n.GetProperty("magicBytes").GetString() ?? "",
                n.GetProperty("p2pPort").GetInt32(),
                n.GetProperty("rpcPort").GetInt32(),
                n.GetProperty("bech32Hrp").GetString() ?? "",
                ResolveAddressByte(n, "pubkeyLeadingChar", "pubkeyAddressPrefix"),
                ResolveAddressByte(n, "scriptLeadingChar", "scriptAddressPrefix"),
                n.GetProperty("secretKeyPrefix").GetInt32(),
                seeds);
        }

        BrandingSpec? branding = null;
        if (root.TryGetProperty("branding", out JsonElement b) && b.ValueKind == JsonValueKind.Object)
        {
            branding = new BrandingSpec(
                GetOptionalString(b, "binaryName"),
                GetOptionalString(b, "brandName"),
                GetOptionalString(b, "confFileName"),
                GetOptionalString(b, "dataDirUnix"),
                GetOptionalString(b, "dataDirOther"));
        }

        EconomicsSpec? economics = null;
        if (root.TryGetProperty("economics", out JsonElement e) && e.ValueKind == JsonValueKind.Object)
        {
            economics = new EconomicsSpec(
                GetOptionalInt(e, "blockTargetSpacingSeconds"),
                GetOptionalInt(e, "subsidyHalvingIntervalBlocks"),
                GetOptionalLong(e, "initialBlockRewardSatoshis"),
                GetOptionalLong(e, "maxMoneySatoshis"));
        }

        DifficultySpec? difficulty = null;
        if (root.TryGetProperty("difficulty", out JsonElement d) && d.ValueKind == JsonValueKind.Object)
        {
            difficulty = new DifficultySpec(
                GetOptionalInt(d, "powTargetTimespanSeconds"),
                GetOptionalBool(d, "allowMinDifficultyBlocks"),
                GetOptionalBool(d, "noRetargeting"));
        }

        CheckpointingSpec? checkpointing = null;
        if (root.TryGetProperty("checkpointing", out JsonElement cp) && cp.ValueKind == JsonValueKind.Object)
        {
            var statics = new List<CheckpointSpec>();
            if (cp.TryGetProperty("static", out JsonElement st) && st.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in st.EnumerateArray())
                {
                    statics.Add(new CheckpointSpec(
                        item.GetProperty("height").GetInt32(),
                        item.GetProperty("hash").GetString() ?? ""));
                }
            }

            // Auto-anchor directive (Tier-2 build-pipeline instruction). Absent -> false/3 (backward-compatible).
            // The count is clamped to 1..3 to match the website form's [Range(1,3)] contract; a hand-edited
            // recipe with an out-of-range value is coerced rather than rejected.
            bool autoAnchor = GetOptionalBool(cp, "autoAnchor") ?? false;
            int autoAnchorCount = Math.Clamp(GetOptionalInt(cp, "autoAnchorCount") ?? 3, 1, 3);

            checkpointing = new CheckpointingSpec(
                statics, GetOptionalInt(cp, "maxReorgDepth"), autoAnchor, autoAnchorCount);
        }

        RewardsSpec? rewards = null;
        if (root.TryGetProperty("rewards", out JsonElement rw) && rw.ValueKind == JsonValueKind.Object)
        {
            LotterySpec? lottery = null;
            if (rw.TryGetProperty("lottery", out JsonElement lt) && lt.ValueKind == JsonValueKind.Object)
            {
                lottery = new LotterySpec(
                    GetOptionalBool(lt, "enabled") ?? false,
                    GetOptionalInt(lt, "oneIn") ?? 100,
                    GetOptionalInt(lt, "bonusMultiplier") ?? 10);
            }

            rewards = new RewardsSpec(lottery);
        }

        MasternodeSpec? masternode = null;
        if (root.TryGetProperty("masternode", out JsonElement mn) && mn.ValueKind == JsonValueKind.Object)
        {
            RewardSplitSpec? rewardSplit = null;
            if (mn.TryGetProperty("rewardSplit", out JsonElement rs) && rs.ValueKind == JsonValueKind.Object)
            {
                // Each percentage is required when the rewardSplit block is present. A missing field
                // defaults to the -1 sentinel so the validator rejects it (out of the 0..100 range).
                rewardSplit = new RewardSplitSpec(
                    GetOptionalInt(rs, "minerPercent") ?? -1,
                    GetOptionalInt(rs, "governancePercent") ?? -1,
                    GetOptionalInt(rs, "masternodePercent") ?? -1);
            }

            masternode = new MasternodeSpec(rewardSplit);
        }

        return new CoinSpec(
            identity, baseChain, baseVersion, algorithm, reward, networks,
            branding, economics, difficulty, checkpointing, rewards, masternode);
    }

    private static string? GetOptionalString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static int? GetOptionalInt(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt32()
            : null;

    private static long? GetOptionalLong(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt64()
            : null;

    private static bool? GetOptionalBool(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean()
            : null;

    /// <summary>
    /// Resolves a base58 version byte for a network. If the ergonomic <paramref name="charKey"/>
    /// (e.g. <c>pubkeyLeadingChar</c> = <c>"M"</c>) is present, the byte is solved so addresses start
    /// with that character; otherwise the raw numeric <paramref name="numKey"/> is used. The char form
    /// fails loud if it is not a chain-achievable base58 leading character.
    /// </summary>
    private static int ResolveAddressByte(JsonElement n, string charKey, string numKey)
    {
        if (n.TryGetProperty(charKey, out JsonElement c) && c.ValueKind == JsonValueKind.String)
        {
            string s = c.GetString() ?? "";
            if (s.Length != 1)
            {
                throw new FormatException($"{charKey} must be a single character");
            }

            AddressPrefixSolver.Solution sol = AddressPrefixSolver.Solve(s[0]);
            if (!sol.Found)
            {
                throw new FormatException(
                    $"{charKey} '{s}' is not achievable as a chain-wide base58 address leading character");
            }

            return sol.VersionByte;
        }

        return n.GetProperty(numKey).GetInt32();
    }

    /// <summary>Reads and parses a recipe file from disk.</summary>
    public static CoinSpec Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(File.ReadAllText(path));
    }
}
