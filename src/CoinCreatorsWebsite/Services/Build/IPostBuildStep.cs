using System.Text;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Recipe;

namespace CoinCreatorsWebsite.Services.Build;

/// <summary>
/// A step that runs AFTER a coin build has succeeded (status set to Ready) but BEFORE the
/// generated source tree on disk is deleted — so steps may read/zip/compile/push the source.
/// Implementations are auto-discovered (assembly scan in Program.cs) and resolved from the
/// build's per-job DI scope, so they may inject <c>AppDbContext</c> and their own services and
/// must SaveChanges themselves. A step MUST be resilient: it should never throw out of the build
/// loop (catch + log) and must be idempotent (a build may be retried). Order is not guaranteed.
/// Examples: provision a private GitHub repo for the order; compile platform wallets.
/// </summary>
public interface IPostBuildStep
{
    Task RunAsync(PostBuildContext context, CancellationToken ct);
}

/// <summary>Inputs available to a post-build step. <see cref="SourceDir"/> is the freshly generated,
/// patched coin source tree (still on disk). Compiled artifacts should be written under
/// <see cref="ArtifactDir"/> and recorded as additional <c>BuildArtifact</c> rows.</summary>
public sealed record PostBuildContext(
    CoinRequest Request,
    CoinRecipeForm Form,
    string SourceDir,
    string OutputRoot,
    string ArtifactDir,
    string BinaryName,
    StringBuilder Log);
