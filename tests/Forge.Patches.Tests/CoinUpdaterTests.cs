using Forge.Algorithms;
using Forge.Core;
using Forge.Genesis;
using Forge.Update;
using Xunit;

namespace Forge.Patches.Tests;

public sealed class CoinUpdaterTests
{
    [Fact]
    public void UpToDate_WhenUpstreamDidNotTouchThePatchedFile()
    {
        using var baseTree = MakeBase("L1\nL2\nL3\n");
        using var outDir = new TempTree();
        var updater = new CoinUpdater(PipelineWith(new StubGenerator()));

        // prev-base == new base => the patched file's upstream content is unchanged.
        UpdateOutcome o = updater.Update(LoadSpec(), baseTree.Root, outDir.Root, previousBaseTreePath: baseTree.Root);

        Assert.Equal(UpdateStatus.UpToDate, o.Status);
        Assert.True(o.Producible);
        Assert.NotEqual(0, o.Patch.Length);          // a wallet patch is still produced
        Assert.Empty(o.UpstreamChangedFiles);
    }

    [Fact]
    public void Updated_WhenUpstreamChangedThePatchedFile()
    {
        using var prevBase = MakeBase("L1\nL2\nL3\n");
        using var newBase = MakeBase("L1\nL2\nL3\nL4-added-upstream\n");
        using var outDir = new TempTree();
        var updater = new CoinUpdater(PipelineWith(new StubGenerator()));

        UpdateOutcome o = updater.Update(LoadSpec(), newBase.Root, outDir.Root, previousBaseTreePath: prevBase.Root);

        Assert.Equal(UpdateStatus.Updated, o.Status);
        Assert.Contains("src/x.txt", o.UpstreamChangedFiles);
    }

    [Fact]
    public void BlockedOnUpstream_WhenAnAnchorIsMissing()
    {
        using var baseTree = MakeBase("L1\nL2\nL3\n");
        using var outDir = new TempTree();
        var updater = new CoinUpdater(PipelineWith(new StubGenerator(failWithPatchAnchor: true)));

        UpdateOutcome o = updater.Update(LoadSpec(), baseTree.Root, outDir.Root);

        Assert.Equal(UpdateStatus.BlockedOnUpstream, o.Status);
        Assert.False(o.Producible);
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private static TempTree MakeBase(string xContent)
    {
        var t = new TempTree();
        t.Write("src/x.txt", xContent);
        return t;
    }

    private static GenerationPipeline PipelineWith(ICoinGenerator g) =>
        new([g], new AlgorithmCatalogue());

    private static CoinSpec LoadSpec() =>
        RecipeLoader.Load(Path.Combine(RepoRoot(), "samples", "mvp-moon.json"));

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "CoinCreators.slnx")))
        {
            d = d.Parent;
        }

        return d?.FullName ?? throw new DirectoryNotFoundException("could not locate the repo root (CoinCreators.slnx)");
    }

    /// <summary>A minimal Bitcoin/sha256d generator that copies the base tree and rewrites one line.</summary>
    private sealed class StubGenerator(bool failWithPatchAnchor = false) : ICoinGenerator
    {
        public CoinFamily Family => CoinFamily.Pow;

        public BaseChain Base => BaseChain.Bitcoin;

        public bool CanGenerate(CoinSpec spec) => true;

        public GenerationResult Generate(CoinSpec spec, GenerationContext context)
        {
            if (failWithPatchAnchor)
            {
                return new GenerationResult(false, [], [Diagnostic.Error("patch", "anchor 'class CMainParams' not found")],
                    new Dictionary<string, GenesisConstants>(StringComparer.Ordinal));
            }

            CopyDir(context.BaseTreePath, context.OutputPath);
            string outFile = Path.Combine(context.OutputPath, "src", "x.txt");
            File.WriteAllText(outFile, File.ReadAllText(outFile).Replace("L2", "L2-BRANDED", StringComparison.Ordinal));

            return new GenerationResult(true, [new GeneratedFile("src/x.txt", "branded")], [],
                new Dictionary<string, GenesisConstants>(StringComparer.Ordinal));
        }

        private static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(dir.Replace(src, dst, StringComparison.Ordinal));
            }

            foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                File.Copy(file, file.Replace(src, dst, StringComparison.Ordinal), overwrite: true);
            }
        }
    }
}
