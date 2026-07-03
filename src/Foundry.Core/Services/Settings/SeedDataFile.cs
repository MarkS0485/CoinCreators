using System.Text.Json;
using System.Text.Json.Nodes;

namespace Foundry.Core.Services.Settings;

/// <summary>
/// Loads the committed factory-default settings from <c>seed-data/settings.json</c> (and, in the
/// Development environment, deep-merges <c>seed-data/settings.Development.json</c> over it) and flattens
/// the result to a <c>key -> value</c> map the <see cref="SettingsSeeder"/> writes into the <c>AppSettings</c>
/// table on first boot. This is the single seed source now that operator/topology config has moved OUT of
/// appsettings.json into the database.
///
/// Representation (matches what <see cref="AppSettingsConfigurationProvider"/> re-flattens on read):
///   - a STRING / number / bool top-level value  => a scalar row (the value as text);
///   - an OBJECT / ARRAY top-level value          => a JSON-blob row (COMPACT json, no newlines, so the
///     provider treats it as JSON to flatten  -  not as a multiline list).
/// Keys whose name starts with <c>_</c> are documentation comments and are skipped.
///
/// NEVER throws: a missing/!valid file yields an empty map and the app falls back to options-class defaults.
/// Contains NO secrets  -  secret values resolve from env / <c>App_Data/dev-secrets.json</c> elsewhere.
/// </summary>
public static class SeedDataFile
{
    private const string SeedDir = "seed-data";
    private const string BaseFile = "settings.json";
    private const string DevFile = "settings.Development.json";

    private static readonly JsonSerializerOptions CompactJson = new() { WriteIndented = false };

    /// <summary>
    /// Returns the flattened factory-default settings (base, with the Development overrides deep-merged in
    /// when <paramref name="environmentName"/> is Development). Empty if the base file is missing/invalid.
    /// </summary>
    public static IReadOnlyDictionary<string, string> LoadFlattened(
        string contentRoot, string environmentName, ILogger? logger = null)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var root = ReadObject(Path.Combine(contentRoot, SeedDir, BaseFile), logger);
        if (root is null)
        {
            return result;
        }

        if (string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase))
        {
            var dev = ReadObject(Path.Combine(contentRoot, SeedDir, DevFile), logger);
            if (dev is not null)
            {
                DeepMerge(root, dev);
            }
        }

        foreach (var kv in root)
        {
            if (kv.Key.StartsWith('_') || kv.Value is null)
            {
                continue; // comment key, or an explicit JSON null
            }
            result[kv.Key] = Represent(kv.Value);
        }

        return result;
    }

    private static JsonObject? ReadObject(string path, ILogger? logger)
    {
        try
        {
            if (!File.Exists(path))
            {
                logger?.LogWarning("Seed-data file not found at {Path}; skipping.", path);
                return null;
            }
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not read/parse seed-data file {Path}; skipping.", path);
            return null;
        }
    }

    /// <summary>Recursively merge <paramref name="overrides"/> into <paramref name="target"/>: when both sides
    /// hold an object at a key, merge them; otherwise the override value replaces the target value.</summary>
    private static void DeepMerge(JsonObject target, JsonObject overrides)
    {
        foreach (var kv in overrides)
        {
            if (kv.Value is JsonObject ovObj && target[kv.Key] is JsonObject tgtObj)
            {
                DeepMerge(tgtObj, ovObj);
            }
            else
            {
                target[kv.Key] = kv.Value?.DeepClone();
            }
        }
    }

    /// <summary>Render a top-level value as the text stored in its AppSetting row.</summary>
    private static string Represent(JsonNode node)
    {
        if (node is JsonObject or JsonArray)
        {
            // Compact (no newlines) so AppSettingsConfigurationProvider flattens it as JSON.
            return node.ToJsonString(CompactJson);
        }

        // JsonValue: a scalar  -  use the underlying element's raw text so numbers/bools round-trip exactly.
        var element = node.GetValue<JsonElement>();
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => string.Empty,
            _ => element.GetRawText(), // numbers as their exact JSON text
        };
    }
}
