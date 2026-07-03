using Foundry.Core.Services.Build;

namespace Foundry.Core.Tests;

/// <summary>
/// <see cref="BaseTreeOptions.CanAutoClone"/>  -  the single decision shared by the startup validator
/// ("will builds for this base work?") and <see cref="BaseTreeProvider"/> (the actual clone). The key
/// case is the commit-only base (no release tag, pinned by SHA): it must be cloneable, since several
/// real bases (Feathercoin, Florincoin, Komodo, Myriadcoin, Peercoin, Verge) carry only a Commit.
/// </summary>
public class BaseTreeCanAutoCloneTests
{
    [Fact]
    public void TaggedBase_CanClone()
    {
        var bt = new BaseTreeOptions { Repo = "https://x/y.git", Tag = "v1.0" };
        Assert.True(bt.CanAutoClone(autoClone: true));
    }

    [Fact]
    public void CommitOnlyBase_CanClone()
    {
        // No Tag, pinned by commit only  -  the case the warning used to (wrongly) flag.
        var bt = new BaseTreeOptions { Repo = "https://x/y.git", Commit = "b6d20b42" };
        Assert.True(bt.CanAutoClone(autoClone: true));
    }

    [Fact]
    public void NoTagAndNoCommit_CannotClone()
    {
        var bt = new BaseTreeOptions { Repo = "https://x/y.git" };
        Assert.False(bt.CanAutoClone(autoClone: true));
    }

    [Fact]
    public void NoRepo_CannotClone()
    {
        var bt = new BaseTreeOptions { Tag = "v1.0", Commit = "abc123" };
        Assert.False(bt.CanAutoClone(autoClone: true));
    }

    [Fact]
    public void AutoCloneOff_CannotClone()
    {
        var bt = new BaseTreeOptions { Repo = "https://x/y.git", Tag = "v1.0", Commit = "abc123" };
        Assert.False(bt.CanAutoClone(autoClone: false));
    }
}
