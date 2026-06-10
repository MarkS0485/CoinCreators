using Xunit;

namespace Forge.Agent.Tests;

public sealed class BaseTreeResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-bases-" + Guid.NewGuid().ToString("N"));

    public BaseTreeResolverTests() => Directory.CreateDirectory(_root);

    [Theory]
    [InlineData("../etc")]
    [InlineData("..")]
    [InlineData("a/b")]          // separator
    [InlineData("foo$bar")]      // shell-ish char
    public void RejectsUnsafeBaseId(string baseId)
    {
        var r = new BaseTreeResolver(_root);
        Assert.Throws<ArgumentException>(() => r.Resolve(baseId));
    }

    [Fact]
    public void RejectsUnsafeRef()
    {
        Directory.CreateDirectory(Path.Combine(_root, "base-bitcoin"));
        var r = new BaseTreeResolver(_root);
        Assert.Throws<ArgumentException>(() => r.Resolve("bitcoin", "../../escape"));
    }

    [Fact]
    public void ResolvesExistingBaseTree()
    {
        string dir = Path.Combine(_root, "base-bitcoin");
        Directory.CreateDirectory(dir);
        var r = new BaseTreeResolver(_root);
        Assert.Equal(dir, r.Resolve("bitcoin"));
    }

    [Fact]
    public void MissingBaseTree_Throws()
    {
        var r = new BaseTreeResolver(_root);
        Assert.Throws<DirectoryNotFoundException>(() => r.Resolve("nonexistent"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
