using System.Text;
using Foundry.Core.Services.Build;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The base-repo manifest + ensure-all surface on <see cref="BaseTreeProvider"/> (P7). Verifies the manifest
/// excludes repo-less bases and names each subdir to match the agent's <c>BaseTreeResolver</c> layout, and that
/// <see cref="BaseTreeProvider.EnsureAllBaseTreesAsync"/> iterates every base (without actually cloning, since
/// AutoClone is off here) and reports a per-base result including the skipped repo-less base.
/// </summary>
public class BaseTreeManifestTests
{
    private static BaseTreeProvider NewProvider(bool autoClone = false)
    {
        var opts = new BuildEngineOptions { AutoClone = autoClone };
        opts.BaseTrees["Bitcoin"] = new BaseTreeOptions
        {
            Path = "App_Data/_bases/bitcoin", Repo = "https://github.com/bitcoin/bitcoin.git", Tag = "v29.1", Commit = "abc123",
        };
        // Commit-only base: no Tag, still a manifest entry (it has a Repo).
        opts.BaseTrees["Verge"] = new BaseTreeOptions
        {
            Path = "App_Data/_bases/verge", Repo = "https://github.com/vergecurrency/verge.git", Commit = "b6d20b42",
        };
        // No Repo => excluded from the manifest, reported as skipped by ensure-all.
        opts.BaseTrees["LocalOnly"] = new BaseTreeOptions { Path = "App_Data/_bases/local" };
        return new BaseTreeProvider(
            new StaticOptionsMonitor<BuildEngineOptions>(opts), TestNotifications.Dispatcher(), NullLogger<BaseTreeProvider>.Instance);
    }

    [Fact]
    public void Manifest_Excludes_RepoLess_And_Names_Subdir_To_Match_Agent_Layout()
    {
        var provider = NewProvider();

        var manifest = provider.Manifest(out var skipped);

        // Only the two bases that carry a Repo are in the manifest; the repo-less base is skipped.
        Assert.Equal(2, manifest.Count);
        Assert.Contains("LocalOnly", skipped);
        Assert.DoesNotContain(manifest, e => e.Name == "LocalOnly");

        // The agent's BaseTreeResolver resolves <FORGE_BASES>/<id> (id = base name), so TargetSubdir == Name.
        var btc = manifest.Single(e => e.Name == "Bitcoin");
        Assert.Equal("Bitcoin", btc.TargetSubdir);
        Assert.Equal("https://github.com/bitcoin/bitcoin.git", btc.Repo);
        Assert.Equal("v29.1", btc.Tag);
        Assert.Equal("abc123", btc.Commit);

        // Commit-only base: Tag is null but it is still a manifest entry.
        var verge = manifest.Single(e => e.Name == "Verge");
        Assert.Null(verge.Tag);
        Assert.Equal("b6d20b42", verge.Commit);
        Assert.Equal("Verge", verge.TargetSubdir);
    }

    [Fact]
    public async Task EnsureAll_Iterates_Every_Base_And_Reports_Skipped()
    {
        // AutoClone off and no tree on disk => each ensure returns null without cloning (no git is invoked),
        // but every manifest base is still iterated and reported, alongside the skipped repo-less base.
        var provider = NewProvider(autoClone: false);
        var log = new StringBuilder();

        var results = await provider.EnsureAllBaseTreesAsync(log, CancellationToken.None);

        // One result per base in the config (2 manifest + 1 skipped).
        Assert.Equal(3, results.Count);
        Assert.Contains(results, r => r.Name == "Bitcoin" && !r.Skipped);
        Assert.Contains(results, r => r.Name == "Verge" && !r.Skipped);
        Assert.Contains(results, r => r.Name == "LocalOnly" && r.Skipped);

        // With AutoClone off and nothing on disk, the two real bases could not be provided (no clone attempted).
        Assert.All(results, r => Assert.False(r.Succeeded));
    }
}
