using Microsoft.Extensions.Hosting;

namespace Foundry.Core.Services.Build.Icons;

/// <summary>
/// Stores a paid customer's uploaded wallet icons on disk, one folder per coin request:
/// <c>{ContentRoot}/App_Data/uploads/{requestId}/icons/icon-{size}.png</c>. Only validated PNGs are
/// written (see <see cref="IconValidation"/>). The <c>IconInjector</c> reads them back at build time
/// to brand the generated source tree; cleanup removes them after a successful build.
/// </summary>
public sealed class CoinIconStore(IHostEnvironment env)
{
    private string Root => Path.Combine(env.ContentRootPath, "App_Data", "uploads");
    private string DirFor(int requestId) => Path.Combine(Root, requestId.ToString(), "icons");
    private string FileFor(int requestId, int size) => Path.Combine(DirFor(requestId), $"icon-{size}.png");

    /// <summary>Persist one validated icon PNG for a request.</summary>
    public async Task SaveAsync(int requestId, int size, byte[] png, CancellationToken ct = default)
    {
        Directory.CreateDirectory(DirFor(requestId));
        await File.WriteAllBytesAsync(FileFor(requestId, size), png, ct);
    }

    /// <summary>size -> absolute path for every stored icon of this request, ascending by size.</summary>
    public IReadOnlyDictionary<int, string> GetFiles(int requestId)
    {
        var result = new SortedDictionary<int, string>();
        foreach (var size in IconSpec.Sizes)
        {
            var path = FileFor(requestId, size);
            if (File.Exists(path))
            {
                result[size] = path;
            }
        }
        return result;
    }

    /// <summary>True if any icon has been stored for this request.</summary>
    public bool HasAny(int requestId) => GetFiles(requestId).Count > 0;

    /// <summary>Best-effort removal of a request's uploaded icons (after a successful build / on restart).</summary>
    public void Delete(int requestId)
    {
        try
        {
            var dir = Path.Combine(Root, requestId.ToString());
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup; a left-over upload folder is harmless.
        }
    }
}
