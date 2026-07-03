namespace Foundry.Core.Services.Settings;

using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

/// <summary>
/// The provider behind <see cref="AppSettingsConfigurationSource"/>. On <see cref="Load"/> it reads the
/// NON-SECRET <c>AppSettings</c> rows directly from SQLite (it has no DI, running during the configuration
/// build) and flattens each value into standard ASP.NET configuration keys, so any bound options type picks
/// the DB value up over appsettings/env.
///
/// It has no access to <see cref="SettingsCatalog"/>, so each value's SHAPE decides its representation:
///   - contains a newline   => a multiline LIST  -  split, trim, drop empties, emit indexed <c>{Key}:{i}</c>;
///   - valid JSON object/array (starts with <c>{</c>/<c>[</c>) => flatten into <c>{Key}:child[:...]</c> paths
///     (arrays as <c>{Key}:0</c>, <c>...:1</c>), mirroring <c>Microsoft.Extensions.Configuration.Json</c>;
///   - otherwise            => the scalar <c>{Key} = Value</c>.
///
/// <see cref="Load"/> NEVER throws: a missing table (fresh DB before <c>Migrate()</c>) or any SQLite error
/// leaves an empty (case-insensitive) <see cref="Data"/> dictionary, so the app boots and falls back to
/// appsettings/env. After the first boot's seed, <see cref="ReloadNow"/> re-runs <see cref="Load"/> + reload.
/// </summary>
public sealed class AppSettingsConfigurationProvider(string connectionString) : ConfigurationProvider
{
    private readonly string _connectionString = connectionString;

    public override void Load()
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Key, Value, IsSecret FROM AppSettings WHERE IsSecret = 0";

            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0))
                {
                    continue;
                }
                var key = reader.GetString(0);
                var value = reader.IsDBNull(1) ? null : reader.GetString(1);
                if (string.IsNullOrEmpty(key) || value is null)
                {
                    continue;
                }

                Emit(key, value, data);
            }
        }
        catch (SqliteException)
        {
            // Fresh DB before Migrate() (no AppSettings table) or any sqlite error: surface NOTHING and let
            // appsettings/env win. MUST NOT throw  -  this runs during the configuration build at startup.
            data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }

        Data = data;
    }

    /// <summary>Re-read the table and notify bound consumers (the seeder calls this once after first-boot seed;
    /// the change-token binder calls it after every settings write).</summary>
    public void ReloadNow()
    {
        Load();
        OnReload();
    }

    /// <summary>Decide a single value's representation by shape and write the resulting key(s) into <paramref name="data"/>.</summary>
    private static void Emit(string key, string value, IDictionary<string, string?> data)
    {
        // 1) Multiline => an indexed list ({Key}:0, {Key}:1, ...)  -  trim, drop empties.
        if (value.Contains('\n'))
        {
            var index = 0;
            foreach (var line in value.Split('\n'))
            {
                var trimmed = line.Trim().Trim('\r');
                if (string.IsNullOrEmpty(trimmed))
                {
                    continue;
                }
                data[$"{key}:{index}"] = trimmed;
                index++;
            }
            return;
        }

        // 2) JSON object/array => flatten into config paths.
        var candidate = value.TrimStart();
        if (candidate.Length > 0 && (candidate[0] == '{' || candidate[0] == '['))
        {
            try
            {
                using var doc = JsonDocument.Parse(value);
                Flatten(key, doc.RootElement, data);
                return;
            }
            catch (JsonException)
            {
                // Not valid JSON after all  -  fall through to the scalar path.
            }
        }

        // 3) Scalar.
        data[key] = value;
    }

    /// <summary>
    /// Flatten a <see cref="JsonElement"/> into configuration paths under <paramref name="prefix"/>, mirroring
    /// <c>Microsoft.Extensions.Configuration.Json</c>: objects -> <c>prefix:propName</c>, arrays -> <c>prefix:index</c>,
    /// primitives -> <c>prefix = text</c> (numbers/bools as their raw text, null as empty).
    /// </summary>
    private static void Flatten(string prefix, JsonElement element, IDictionary<string, string?> data)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    Flatten($"{prefix}:{prop.Name}", prop.Value, data);
                }
                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Flatten($"{prefix}:{index}", item, data);
                    index++;
                }
                break;

            case JsonValueKind.String:
                data[prefix] = element.GetString();
                break;

            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                data[prefix] = string.Empty;
                break;

            default:
                // Numbers / true / false: their raw JSON text is exactly what configuration expects.
                data[prefix] = element.GetRawText();
                break;
        }
    }
}
