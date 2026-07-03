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

    [Fact]
    public async Task Build_Success_EmitsGeneratedSlackEvent()
    {
        var posts = new List<(string Channel, string Text)>();
        var slack = CapturingSink(posts);
        var runner = new JobRunner(PipelineWith(new StubGenerator()), new FakeResolver(_baseDir), _work, slack: slack);

        JobResult r = await runner.RunAsync(Job("g-ok", JobVerb.Build), (_, _) => Task.CompletedTask, default);
        Assert.Equal("ok", r.Status);

        await Settle(posts);
        Assert.Contains(posts, p => p.Channel == "server-messages" && p.Text.Contains("generated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_GenerationFailure_EmitsForgeErrorSlackEvent()
    {
        var posts = new List<(string Channel, string Text)>();
        var slack = CapturingSink(posts);
        var runner = new JobRunner(PipelineWith(new StubGenerator(failPatch: true)), new FakeResolver(_baseDir), _work, slack: slack);

        JobResult r = await runner.RunAsync(Job("g-fail", JobVerb.Build), (_, _) => Task.CompletedTask, default);
        Assert.Equal("failed", r.Status);

        await Settle(posts);
        Assert.Contains(posts, p => p.Channel == "forge-errors" && p.Text.Contains("generation FAILED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_Hook_RegtestOkMarker_EmitsRegtestAccepted()
    {
        if (!OperatingSystem.IsWindows()) { return; } // hook script is .cmd; the marker-scan logic is OS-independent

        string hook = WriteCmdHook($"@echo off\r\necho {JobRunner.RegtestOkMarker} 00deadbeef\r\nexit /b 0\r\n");
        var posts = new List<(string Channel, string Text)>();
        var slack = CapturingSink(posts);
        var runner = new JobRunner(PipelineWith(new StubGenerator()), new FakeResolver(_baseDir), _work, buildHook: hook, slack: slack);

        JobResult r = await runner.RunAsync(Job("rt-ok", JobVerb.Build), (_, _) => Task.CompletedTask, default);
        Assert.Equal("ok", r.Status);

        await Settle(posts);
        Assert.Contains(posts, p => p.Channel == "server-messages" && p.Text.Contains("built daemon", StringComparison.Ordinal));
        Assert.Contains(posts, p => p.Channel == "server-messages"
            && p.Text.Contains("regtest genesis accepted", StringComparison.Ordinal)
            && p.Text.Contains("00deadbeef", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_Hook_RegtestFailMarker_EmitsRegtestFailed()
    {
        if (!OperatingSystem.IsWindows()) { return; }

        // Hook compiles ok (exit 0) but the regtest smoke test rejected genesis  -  a forge-errors alert, no false success.
        string hook = WriteCmdHook($"@echo off\r\necho {JobRunner.RegtestFailMarker} genesis rejected by node\r\nexit /b 0\r\n");
        var posts = new List<(string Channel, string Text)>();
        var slack = CapturingSink(posts);
        var runner = new JobRunner(PipelineWith(new StubGenerator()), new FakeResolver(_baseDir), _work, buildHook: hook, slack: slack);

        JobResult r = await runner.RunAsync(Job("rt-fail", JobVerb.Build), (_, _) => Task.CompletedTask, default);
        Assert.Equal("ok", r.Status); // the compile itself succeeded

        await Settle(posts);
        Assert.Contains(posts, p => p.Channel == "forge-errors"
            && p.Text.Contains("regtest genesis FAILED", StringComparison.Ordinal)
            && p.Text.Contains("genesis rejected by node", StringComparison.Ordinal));
        Assert.DoesNotContain(posts, p => p.Text.Contains("regtest genesis accepted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_Hook_NonZeroExit_EmitsBuildFailed()
    {
        if (!OperatingSystem.IsWindows()) { return; }

        string hook = WriteCmdHook("@echo off\r\necho compiling...\r\nexit /b 5\r\n");
        var posts = new List<(string Channel, string Text)>();
        var slack = CapturingSink(posts);
        var runner = new JobRunner(PipelineWith(new StubGenerator()), new FakeResolver(_baseDir), _work, buildHook: hook, slack: slack);

        JobResult r = await runner.RunAsync(Job("b-fail", JobVerb.Build), (_, _) => Task.CompletedTask, default);
        Assert.Equal("failed", r.Status);
        Assert.Equal(5, r.ExitCode);

        await Settle(posts);
        Assert.Contains(posts, p => p.Channel == "forge-errors"
            && p.Text.Contains("build FAILED", StringComparison.Ordinal)
            && p.Text.Contains("exit 5", StringComparison.Ordinal));
    }

    // ---- harness ---------------------------------------------------------------------------------

    private static SlackSink CapturingSink(List<(string Channel, string Text)> posts) =>
        new("agent-test", new SlackChannels(), (ch, text, _, _) =>
        {
            lock (posts) { posts.Add((ch, text)); }
            return Task.FromResult(true);
        });

    private static async Task Settle(List<(string Channel, string Text)> posts)
    {
        // Slack events post fire-and-forget; give them a moment to land before asserting.
        for (int i = 0; i < 50; i++)
        {
            bool any;
            lock (posts) { any = posts.Count > 0; }
            if (any) { break; }
            await Task.Delay(10);
        }
        await Task.Delay(40); // let any sibling events of the same job also land
    }

    private string WriteCmdHook(string contents)
    {
        string path = Path.Combine(_work, "build-hook-" + Guid.NewGuid().ToString("N") + ".cmd");
        File.WriteAllText(path, contents);
        return path;
    }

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
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "CoinCreators.slnx"))) { d = d.Parent; }
        return d?.FullName ?? throw new DirectoryNotFoundException("CoinCreators.slnx not found");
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
