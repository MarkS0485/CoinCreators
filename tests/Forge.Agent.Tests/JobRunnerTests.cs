using Forge.Algorithms;
using Forge.Core;
using Forge.Genesis;
using Forge.Protocol;
using Xunit;

namespace Forge.Agent.Tests;

public sealed class JobRunnerTests : IDisposable
{
    private readonly string _baseDir = NewTemp();
    private readonly string _work = NewTemp();

    public JobRunnerTests()
    {
        Directory.CreateDirectory(Path.Combine(_baseDir, "src"));
        File.WriteAllText(Path.Combine(_baseDir, "src", "x.txt"), "L1\nL2\nL3\n");
    }

    [Fact]
    public async Task Status_ReportsReady()
    {
        JobResult r = await Run(new JobRequest { JobId = "s1", Verb = JobVerb.Status });
        Assert.Equal("ok", r.Status);
    }

    [Fact]
    public async Task Patchset_ProducesPatch()
    {
        JobResult r = await Run(Job("p1", JobVerb.Patchset));
        Assert.Equal("ok", r.Status);
        Assert.False(string.IsNullOrEmpty(r.Patch));
        Assert.Contains("L2-BRANDED", r.Patch!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_SameBase_IsUpToDate()
    {
        JobResult r = await Run(Job("u1", JobVerb.Update) with { PreviousBaseRef = "any" });
        Assert.Equal("uptodate", r.Status);
        Assert.Equal(0, r.ExitCode);
    }

    [Fact]
    public async Task Build_NoHook_GeneratesOnly()
    {
        JobResult r = await Run(Job("b1", JobVerb.Build));
        Assert.Equal("ok", r.Status);
        Assert.Contains("no compile hook", r.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Publish_NoHook_Fails()
    {
        JobResult r = await Run(Job("pub1", JobVerb.Publish) with { CoinId = "abc" });
        Assert.Equal("failed", r.Status);
    }

    [Fact]
    public async Task BlockedOnUpstream_WhenAnchorMissing()
    {
        var runner = new JobRunner(PipelineWith(new StubGenerator(failPatch: true)), new FakeResolver(_baseDir), _work);
        var log = new List<string>();
        JobResult r = await runner.RunAsync(Job("blk", JobVerb.Update), (s, t) => { log.Add(t); return Task.CompletedTask; }, default);
        Assert.Equal("blocked-on-upstream", r.Status);
        Assert.Equal(3, r.ExitCode);
    }

    [Fact]
    public async Task JobId_WithTraversal_IsRejected()
    {
        JobResult r = await Run(Job("../escape", JobVerb.Patchset));
        Assert.Equal("failed", r.Status);
    }

    // ---- harness ---------------------------------------------------------------------------------

    private Task<JobResult> Run(JobRequest job)
    {
        var runner = new JobRunner(PipelineWith(new StubGenerator()), new FakeResolver(_baseDir), _work);
        return runner.RunAsync(job, (_, _) => Task.CompletedTask, default);
    }

    private static JobRequest Job(string id, JobVerb verb) => new()
    {
        JobId = id,
        Verb = verb,
        RecipeJson = File.ReadAllText(Path.Combine(RepoRoot(), "samples", "mvp-moon.json")),
        BaseId = "bitcoin",
    };

    private static GenerationPipeline PipelineWith(ICoinGenerator g) => new([g], new AlgorithmCatalogue());

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Forge.slnx"))) { d = d.Parent; }
        return d?.FullName ?? throw new DirectoryNotFoundException("Forge.slnx not found");
    }

    private static string NewTemp()
    {
        string p = Path.Combine(Path.GetTempPath(), "forge-agent-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(p);
        return p;
    }

    public void Dispose()
    {
        foreach (string d in new[] { _baseDir, _work })
        {
            try { Directory.Delete(d, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class FakeResolver(string dir) : IBaseTreeResolver
    {
        public string Resolve(string baseId, string? @ref = null) => dir;
    }

    private sealed class StubGenerator(bool failPatch = false) : ICoinGenerator
    {
        public CoinFamily Family => CoinFamily.Pow;
        public BaseChain Base => BaseChain.Bitcoin;
        public bool CanGenerate(CoinSpec spec) => true;

        public GenerationResult Generate(CoinSpec spec, GenerationContext context)
        {
            if (failPatch)
            {
                return new GenerationResult(false, [], [Diagnostic.Error("patch", "anchor not found")],
                    new Dictionary<string, GenesisConstants>(StringComparer.Ordinal));
            }

            foreach (string dir in Directory.GetDirectories(context.BaseTreePath, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(dir.Replace(context.BaseTreePath, context.OutputPath, StringComparison.Ordinal));
            }

            Directory.CreateDirectory(context.OutputPath);
            foreach (string f in Directory.GetFiles(context.BaseTreePath, "*", SearchOption.AllDirectories))
            {
                string dst = f.Replace(context.BaseTreePath, context.OutputPath, StringComparison.Ordinal);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(f, dst, overwrite: true);
            }

            string outFile = Path.Combine(context.OutputPath, "src", "x.txt");
            File.WriteAllText(outFile, File.ReadAllText(outFile).Replace("L2", "L2-BRANDED", StringComparison.Ordinal));
            return new GenerationResult(true, [new GeneratedFile("src/x.txt", "branded")], [],
                new Dictionary<string, GenesisConstants>(StringComparer.Ordinal));
        }
    }
}
