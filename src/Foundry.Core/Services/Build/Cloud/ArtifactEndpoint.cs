using System.Net;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Serves a named build-farm artifact (<c>GET /forge/artifacts/{name}</c>) to a booting box, gated by a
/// short-lived HMAC-signed bearer token minted by <see cref="IArtifactUrlSigner"/>. Mapped in Program.cs
/// (not browser-facing). NOT gated on <c>Hyperstack:Enabled</c>  -  a box boots and fetches regardless  -  but
/// useless without a valid token:
/// <list type="bullet">
/// <item>401 (with a ProblemDetails-style body) when the <c>Authorization: Bearer</c> token is absent/expired/forged;</item>
/// <item>404 when the artifact file is not present (e.g. <c>publish-agent.ps1</c> was never run);</item>
/// <item>200 streaming the file with its content-type otherwise.</item>
/// </list>
/// The <c>{name}</c> maps to a path UNDER the configured artifacts directory only: <c>forge-agent</c> =>
/// <c>{dir}/forge-agent/forge-agent</c>; <c>base-bundle/&lt;id&gt;</c> => <c>{dir}/base-bundle/&lt;id&gt;.tar.gz</c>.
/// Any name that escapes the directory (traversal, rooted, bad chars) is rejected as 404.
/// </summary>
public sealed class ArtifactEndpoint(
    IArtifactUrlSigner signer,
    IOptionsMonitor<ArtifactOptions> options,
    IWebHostEnvironment env,
    ILogger<ArtifactEndpoint> logger)
{
    /// <summary>The mapped route (Program.cs): <c>/forge/artifacts/{name}</c> where <c>name</c> may contain slashes.</summary>
    public const string Path = "/forge/artifacts/{*name}";

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public async Task HandleAsync(HttpContext context, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // Validate the bearer token FIRST (constant-time, expiry-checked)  -  before touching the filesystem,
        // so an unauthenticated caller cannot probe which artifacts exist.
        var token = ExtractBearer(context.Request);
        var tokenResult = signer.Validate(name, token);
        if (tokenResult != ArtifactTokenError.None)
        {
            await Unauthorized(context, tokenResult);
            return;
        }

        if (!TryResolvePath(name, out var path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!File.Exists(path))
        {
            logger.LogInformation("Artifact '{Name}' requested but no file present at the resolved path.", name);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!ContentTypes.TryGetContentType(path, out var contentType))
        {
            contentType = "application/octet-stream";
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = contentType;
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.SendFileAsync(path, context.RequestAborted);
    }

    private static string? ExtractBearer(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return header[prefix.Length..].Trim();
        }
        return null;
    }

    /// <summary>
    /// Map an artifact name to a concrete file UNDER the artifacts directory. <c>forge-agent</c> => the
    /// single-file binary; <c>base-bundle/&lt;id&gt;</c> => the bundle tarball. Returns false (caller => 404)
    /// for any name that resolves outside the artifacts root.
    /// </summary>
    private bool TryResolvePath(string name, out string path)
    {
        path = string.Empty;

        var root = options.CurrentValue.Directory;
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }
        if (!System.IO.Path.IsPathRooted(root))
        {
            root = System.IO.Path.Combine(env.ContentRootPath, root);
        }
        var rootFull = System.IO.Path.GetFullPath(root);

        var trimmed = name.Trim().Trim('/');

        // Reject anything with backslashes, drive roots, or empty segments before we build a path.
        if (trimmed.Length == 0 || trimmed.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        string relative = trimmed.Equals("forge-agent", StringComparison.Ordinal)
            ? "forge-agent/forge-agent"
            : trimmed.StartsWith("base-bundle/", StringComparison.Ordinal)
                ? trimmed + ".tar.gz"
                : trimmed; // any other name maps 1:1 under the root (still traversal-checked below)

        var candidate = System.IO.Path.GetFullPath(System.IO.Path.Combine(rootFull, relative));

        // Containment check: the resolved path must sit under the artifacts root.
        var rootWithSep = rootFull.EndsWith(System.IO.Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + System.IO.Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootWithSep, StringComparison.Ordinal))
        {
            return false;
        }

        path = candidate;
        return true;
    }

    private static async Task Unauthorized(HttpContext context, ArtifactTokenError error)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "application/problem+json";
        var code = error switch
        {
            ArtifactTokenError.NoKey => "artifact.no_signing_key",
            ArtifactTokenError.Expired => "artifact.token_expired",
            ArtifactTokenError.BadSignature => "artifact.bad_signature",
            _ => "artifact.token_required",
        };
        var detail = WebUtility.HtmlEncode(error switch
        {
            ArtifactTokenError.Expired => "The artifact token has expired.",
            ArtifactTokenError.BadSignature => "The artifact token signature is invalid.",
            ArtifactTokenError.NoKey => "Artifact signing is not configured on the server.",
            _ => "A valid signed artifact token is required (Authorization: Bearer ...).",
        });
        var json =
            $"{{\"type\":\"https://httpstatuses.com/401\",\"title\":\"Unauthorized\",\"status\":401,\"code\":\"{code}\",\"detail\":\"{detail}\"}}";
        await context.Response.WriteAsync(json);
    }
}
