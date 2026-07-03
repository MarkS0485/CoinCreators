namespace Forge.Agent;

/// <summary>Resolves a base id (e.g. <c>bitcoin</c>) to an on-disk upstream source tree on the build box.</summary>
public interface IBaseTreeResolver
{
    /// <summary>Returns the local path of the base tree for <paramref name="baseId"/>, or throws if it is not available.</summary>
    string Resolve(string baseId, string? @ref = null);
}

/// <summary>
/// Default resolver: base trees live on the box under a root (default <c>~/base-&lt;id&gt;</c>, overridable
/// via the <c>FORGE_BASES</c> environment variable as a directory whose children are <c>&lt;id&gt;</c> or
/// <c>base-&lt;id&gt;</c>). It only resolves what is already on disk  -  cloning/pinning upstream is the
/// portal's "resolve latest" responsibility, not a wire-triggered side effect.
/// </summary>
public sealed class BaseTreeResolver : IBaseTreeResolver
{
    private readonly string _root;

    /// <summary>Creates a resolver rooted at <paramref name="root"/> (defaults to <c>FORGE_BASES</c> or the home directory).</summary>
    public BaseTreeResolver(string? root = null)
    {
        _root = root
            ?? Environment.GetEnvironmentVariable("FORGE_BASES")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    /// <inheritdoc />
    public string Resolve(string baseId, string? @ref = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseId);
        if (!IsSafeSegment(baseId))
        {
            throw new ArgumentException($"invalid base id '{baseId}'", nameof(baseId));
        }

        // @ref is currently advisory (the default resolver keys only on baseId), but it is wire-controlled,
        // so validate it now so a future ref-aware resolver inherits the guard instead of a traversal hole.
        if (@ref is not null && !IsSafeSegment(@ref))
        {
            throw new ArgumentException($"invalid base ref '{@ref}'", nameof(@ref));
        }

        foreach (string candidate in new[] { Path.Combine(_root, "base-" + baseId), Path.Combine(_root, baseId) })
        {
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException(
            $"base tree for '{baseId}' not found under {_root} (expected base-{baseId} or {baseId}).");
    }

    /// <summary>A safe path segment: a non-rooted slug with no traversal and no separators/invalid chars.</summary>
    private static bool IsSafeSegment(string s) =>
        s.Length <= 128
        && !s.Contains("..", StringComparison.Ordinal)
        && !Path.IsPathRooted(s)
        && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
