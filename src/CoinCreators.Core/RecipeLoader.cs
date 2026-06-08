using System.Text.Json;

namespace CoinCreators.Core;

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
            networks[net.Name] = new NetworkSpec(
                n.GetProperty("nTime").GetUInt32(),
                n.GetProperty("nBits").GetString() ?? "",
                n.GetProperty("magicBytes").GetString() ?? "",
                n.GetProperty("p2pPort").GetInt32(),
                n.GetProperty("rpcPort").GetInt32(),
                n.GetProperty("bech32Hrp").GetString() ?? "",
                n.GetProperty("pubkeyAddressPrefix").GetInt32(),
                n.GetProperty("scriptAddressPrefix").GetInt32(),
                n.GetProperty("secretKeyPrefix").GetInt32());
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

        return new CoinSpec(identity, baseChain, baseVersion, algorithm, reward, networks, branding);
    }

    private static string? GetOptionalString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    /// <summary>Reads and parses a recipe file from disk.</summary>
    public static CoinSpec Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(File.ReadAllText(path));
    }
}
