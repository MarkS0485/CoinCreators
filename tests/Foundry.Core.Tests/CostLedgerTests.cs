using System.Net;
using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The COGS cost ledger (P9): <see cref="CostLedger"/> open/close maths + idempotency, the rollup
/// (<see cref="ICostLedger.SummariseAsync"/>) grouping + open-box accrual, and the duration-weighted
/// per-order apportionment (<see cref="ICostLedger.CostForOrderAsync"/>). Plus the lifecycle hook
/// (<see cref="RemoteServerService.UpsertCloudBoxAsync"/> opens / <see cref="RemoteServerService.MarkCloudBoxTerminatedAsync"/>
/// closes) and the best-effort <see cref="HyperstackBalance"/> guard. In-memory sqlite + a fake clock.
/// </summary>
public class CostLedgerTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;
    private readonly FakeClock _clock;

    public CostLedgerTests()
    {
        _clock = new FakeClock(new DateTime(2026, 6, 10, 12, 0, 0, DateTimeKind.Utc));
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        services.AddScoped<ICostLedger, CostLedger>();
        services.Configure<Foundry.Core.Services.Slack.SlackOptions>(_ => { });
        services.AddSingleton<Foundry.Core.Services.Notifications.NotificationDispatcher>();
        services.AddScoped<RemoteServerService>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private sealed class FakeClock(DateTime now) : TimeProvider
    {
        public DateTime UtcNow { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(UtcNow, DateTimeKind.Utc));
    }

    private CostLedger NewLedger(AppDbContext db) => new(db, _clock, NullLogger<CostLedger>.Instance);

    // ---- Open / close ----

    [Fact]
    public async Task OpenThenClose_Computes_Cost_Rate_Times_Hours()
    {
        var start = _clock.UtcNow;
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ledger = NewLedger(db);

        await ledger.OpenAsync("vm-1", "agent-1", "small", "n3-RTX-A4000x1", "NORWAY-1",
            BuildJobClass.Paid, hourlyRate: 1.00m, isCpuOnly: false, startedUtc: start);

        // 2.5h @ $1.00 = $2.50.
        var cost = await ledger.CloseAsync("vm-1", start.AddHours(2.5));
        Assert.Equal(2.50m, cost);

        var entry = await db.BoxCostEntries.AsNoTracking().SingleAsync(e => e.CloudBoxId == "vm-1");
        Assert.Equal(2.50m, entry.ComputedCost);
        Assert.NotNull(entry.EndedUtc);
    }

    [Fact]
    public async Task Open_Is_Idempotent_On_BoxId()
    {
        var start = _clock.UtcNow;
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ledger = NewLedger(db);

        await ledger.OpenAsync("vm-1", "a", "small", "f", "r", BuildJobClass.Paid, 1.00m, false, start);
        await ledger.OpenAsync("vm-1", "a", "small", "f", "r", BuildJobClass.Paid, 9.99m, false, start); // ignored

        var entries = await db.BoxCostEntries.AsNoTracking().Where(e => e.CloudBoxId == "vm-1").ToListAsync();
        Assert.Single(entries);
        Assert.Equal(1.00m, entries[0].HourlyRate); // the second open did NOT overwrite the rate
    }

    [Fact]
    public async Task Close_Is_Idempotent_And_NoOp_On_Unknown()
    {
        var start = _clock.UtcNow;
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ledger = NewLedger(db);

        await ledger.OpenAsync("vm-1", "a", "small", "f", "r", BuildJobClass.Paid, 1.00m, false, start);
        var first = await ledger.CloseAsync("vm-1", start.AddHours(2));
        var second = await ledger.CloseAsync("vm-1", start.AddHours(5)); // already closed -> no-op
        var unknown = await ledger.CloseAsync("nope", start.AddHours(1)); // unknown -> no-op

        Assert.Equal(2.00m, first);
        Assert.Null(second);
        Assert.Null(unknown);

        var entry = await db.BoxCostEntries.AsNoTracking().SingleAsync(e => e.CloudBoxId == "vm-1");
        Assert.Equal(2.00m, entry.ComputedCost); // unchanged by the second close
    }

    // ---- Summarise ----

    [Fact]
    public async Task Summarise_Accrues_Open_Entry_To_Now()
    {
        var start = _clock.UtcNow;
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ledger = NewLedger(db);

        // Open box, never closed; advance the clock 3h.
        await ledger.OpenAsync("vm-open", "a", "small", "f", "NORWAY-1", BuildJobClass.Paid, 2.00m, false, start);
        _clock.UtcNow = start.AddHours(3);

        var summary = await ledger.SummariseAsync(start.AddDays(-1), start.AddDays(1));

        // 3h @ $2.00 = $6.00, accrued to now.
        Assert.Equal(6.00m, summary.GrandTotal);
        Assert.Equal(1, summary.OpenBoxCount);
    }

    [Fact]
    public async Task Summarise_Groups_By_Day_JobClass_And_TierRegion()
    {
        var day1 = new DateTime(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc);
        var day2 = new DateTime(2026, 6, 2, 9, 0, 0, DateTimeKind.Utc);
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ledger = NewLedger(db);

        // Day1: a Paid small NORWAY box, 2h @ $1.00 = $2.00.
        await ledger.OpenAsync("vm-a", "a", "small", "fa", "NORWAY-1", BuildJobClass.Paid, 1.00m, false, day1);
        await ledger.CloseAsync("vm-a", day1.AddHours(2));
        // Day2: a Testing cpu CANADA box, 4h @ $0.50 = $2.00.
        await ledger.OpenAsync("vm-b", "b", "cpu", "fb", "CANADA-1", BuildJobClass.Testing, 0.50m, true, day2);
        await ledger.CloseAsync("vm-b", day2.AddHours(4));

        var summary = await ledger.SummariseAsync(day1.AddDays(-1), day2.AddDays(1));

        Assert.Equal(4.00m, summary.GrandTotal);

        Assert.Equal(2, summary.ByDay.Count);
        Assert.Equal(2.00m, summary.ByDay.Single(d => d.Day == new DateOnly(2026, 6, 1)).Cost);
        Assert.Equal(2.00m, summary.ByDay.Single(d => d.Day == new DateOnly(2026, 6, 2)).Cost);

        Assert.Equal(2.00m, summary.ByJobClass.Single(j => j.JobClass == BuildJobClass.Paid).Cost);
        Assert.Equal(2.00m, summary.ByJobClass.Single(j => j.JobClass == BuildJobClass.Testing).Cost);

        Assert.Equal(2.00m, summary.ByTierRegion.Single(t => t.Tier == "small" && t.Region == "NORWAY-1").Cost);
        Assert.Equal(2.00m, summary.ByTierRegion.Single(t => t.Tier == "cpu" && t.Region == "CANADA-1").Cost);
    }

    // ---- Per-order apportionment ----

    [Fact]
    public async Task CostForOrder_Apportions_Box_Cost_Across_Two_Builds_By_Duration()
    {
        var start = _clock.UtcNow;
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ledger = NewLedger(db);

        // One box that cost $1.00.
        await ledger.OpenAsync("vm-1", "agent-1", "small", "f", "NORWAY-1", BuildJobClass.Paid, 1.00m, false, start);
        await ledger.CloseAsync("vm-1", start.AddHours(1)); // 1h @ $1.00 = $1.00

        // A RemoteServer row mapping a server id -> that box.
        var server = new RemoteServer
        {
            Name = "agent-1", Kind = RemoteServerKind.Remote, AgentId = "agent-1", CloudBoxId = "vm-1",
        };
        db.RemoteServers.Add(server);
        await db.SaveChangesAsync();

        // The order's coin request + two builds on that box: 30m and 90m.
        var req = new Foundry.Core.Models.CoinRequest { OwnerUserId = "u", Name = "C", Ticker = "C" };
        db.CoinRequests.Add(req);
        await db.SaveChangesAsync();

        db.BuildRuns.AddRange(
            new BuildRun
            {
                CoinRequestId = req.Id, Attempt = 1, Outcome = Foundry.Core.Models.CoinRequestStatus.Ready,
                AssignedServerId = server.Id, StartedUtc = start, FinishedUtc = start.AddMinutes(30),
            },
            new BuildRun
            {
                CoinRequestId = req.Id, Attempt = 2, Outcome = Foundry.Core.Models.CoinRequestStatus.Ready,
                AssignedServerId = server.Id, StartedUtc = start, FinishedUtc = start.AddMinutes(90),
            });
        await db.SaveChangesAsync();

        var cogs = await ledger.CostForOrderAsync(req.Id);

        // Total durations on the box = 30 + 90 = 120m. Shares: 30/120 x $1.00 = $0.25; 90/120 x $1.00 = $0.75.
        Assert.Equal(1.00m, cogs.TotalCost);
        Assert.Equal(2, cogs.Builds.Count);
        Assert.Contains(cogs.Builds, b => b.Cost == 0.25m);
        Assert.Contains(cogs.Builds, b => b.Cost == 0.75m);
    }

    // ---- Lifecycle hook (the central choke points) ----

    [Fact]
    public async Task Upsert_Opens_And_Terminate_Closes_The_Ledger_Line()
    {
        var start = _clock.UtcNow;
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();

        await servers.UpsertCloudBoxAsync(
            agentId: "agent-x", cloudBoxId: "vm-x", tier: "small", cores: 4, ramGb: 16,
            provisionedUtc: start, ct: default,
            flavorName: "n3-RTX-A4000x1", region: "NORWAY-1",
            jobClass: BuildJobClass.Paid, hourlyRate: 0.50m, isCpuOnly: false);

        var opened = await db.BoxCostEntries.AsNoTracking().SingleAsync(e => e.CloudBoxId == "vm-x");
        Assert.Null(opened.EndedUtc);
        Assert.Equal(0.50m, opened.HourlyRate);
        Assert.Equal("n3-RTX-A4000x1", opened.FlavorName);
        Assert.Equal(BuildJobClass.Paid, opened.JobClass);

        // Advance 2h and terminate -> the line closes with a computed cost.
        _clock.UtcNow = start.AddHours(2);
        await servers.MarkCloudBoxTerminatedAsync("vm-x");

        var closed = await db.BoxCostEntries.AsNoTracking().SingleAsync(e => e.CloudBoxId == "vm-x");
        Assert.NotNull(closed.EndedUtc);
        Assert.NotNull(closed.ComputedCost);
        Assert.Equal(1.00m, closed.ComputedCost); // 2h @ $0.50
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}

/// <summary>
/// The best-effort <see cref="HyperstackBalance"/> guard: all-404 => unknown => provisioning allowed; a manual
/// balance below the threshold => blocked, above => allowed. Uses a stub HTTP handler for the endpoint paths.
/// </summary>
public class HyperstackBalanceTests
{
    private sealed class StubHandler(HttpStatusCode status, string? body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body ?? string.Empty),
            });
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HyperstackBalance NewBalance(BalanceGuardOptions guard, HttpStatusCode status = HttpStatusCode.NotFound, string? body = null)
    {
        var hyper = new HyperstackOptions { Enabled = true, ApiKeyEnvVar = "TEST_HS_KEY_FOR_BALANCE" };
        Environment.SetEnvironmentVariable("TEST_HS_KEY_FOR_BALANCE", "k"); // so ResolveApiKey succeeds
        return new HyperstackBalance(
            new StubHttpClientFactory(new StubHandler(status, body)),
            new StaticOptionsMonitor<HyperstackOptions>(hyper),
            new StaticOptionsMonitor<BalanceGuardOptions>(guard),
            new TestSecretResolver(),
            TimeProvider.System,
            NullLogger<HyperstackBalance>.Instance);
    }

    [Fact]
    public async Task AllEndpoints_404_Yields_Unknown_And_Provisioning_Allowed()
    {
        var guard = new BalanceGuardOptions
        {
            CandidateEndpoints = ["billing/balance", "account/balance"],
            LowBalanceThreshold = 100m,
        };
        var balance = NewBalance(guard, HttpStatusCode.NotFound);

        Assert.Null(await balance.GetBalanceAsync());
        Assert.True(await balance.ProvisioningAllowedAsync()); // unknown never blocks
    }

    [Fact]
    public async Task ManualBalance_Below_Threshold_Blocks()
    {
        var guard = new BalanceGuardOptions { ManualBalance = 5m, LowBalanceThreshold = 10m };
        var balance = NewBalance(guard);

        Assert.Equal(5m, await balance.GetBalanceAsync());
        Assert.False(await balance.ProvisioningAllowedAsync());
    }

    [Fact]
    public async Task ManualBalance_Above_Threshold_Allows()
    {
        var guard = new BalanceGuardOptions { ManualBalance = 50m, LowBalanceThreshold = 10m };
        var balance = NewBalance(guard);

        Assert.Equal(50m, await balance.GetBalanceAsync());
        Assert.True(await balance.ProvisioningAllowedAsync());
    }

    [Fact]
    public async Task OffByDefault_NoConfig_Yields_Unknown_And_Allowed()
    {
        // No manual balance, no endpoints -> always unknown, always allowed (the shipped default).
        var balance = NewBalance(new BalanceGuardOptions());

        Assert.Null(await balance.GetBalanceAsync());
        Assert.True(await balance.ProvisioningAllowedAsync());
    }

    [Fact]
    public async Task LiveEndpoint_Returns_Parseable_Balance()
    {
        var guard = new BalanceGuardOptions { CandidateEndpoints = ["billing/balance"], LowBalanceThreshold = 10m };
        var balance = NewBalance(guard, HttpStatusCode.OK, "{\"balance\": 42.5}");

        Assert.Equal(42.5m, await balance.GetBalanceAsync());
        Assert.True(await balance.ProvisioningAllowedAsync());
    }
}
