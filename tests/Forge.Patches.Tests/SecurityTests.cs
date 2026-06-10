using Forge.Patches;
using Xunit;

namespace Forge.Patches.Tests;

public sealed class SecurityTests
{
    [Fact]
    public void RelativeTraversalPath_IsRejected_NotWritten()
    {
        string evil =
            "diff --git a/x b/../../../escape.txt\nnew file mode 100644\n--- /dev/null\n+++ b/../../../escape.txt\n@@ -0,0 +1 @@\n+pwned\n";
        using var t = new TempTree();
        ApplyResult r = PatchApplier.Apply(evil, t.Root, writeFiles: true);

        Assert.False(r.Success);
        Assert.Contains(r.Files, f => !f.Applied && f.Reason!.Contains("escape", System.StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(t.Root, "..", "..", "..", "escape.txt")));
    }

    [Fact]
    public void AbsolutePath_IsRejected()
    {
        string abs = System.OperatingSystem.IsWindows() ? "C:/Windows/Temp/forge-pwn.txt" : "/tmp/forge-pwn-xyz.txt";
        string evil =
            $"diff --git a/x b/{abs}\nnew file mode 100644\n--- /dev/null\n+++ b/{abs}\n@@ -0,0 +1 @@\n+pwned\n";
        using var t = new TempTree();
        ApplyResult r = PatchApplier.Apply(evil, t.Root, writeFiles: true);

        Assert.False(r.Success);
        Assert.False(File.Exists(abs));
    }

    [Fact]
    public void OverflowingHunkHeader_ThrowsHandledFormatException()
    {
        string bad =
            "diff --git a/f b/f\n--- a/f\n+++ b/f\n@@ -99999999999999999,1 +1,1 @@\n-x\n+y\n";
        using var t = new TempTree();
        t.Write("f", "x\n");
        Assert.Throws<System.FormatException>(() => PatchApplier.Apply(bad, t.Root));
    }
}
