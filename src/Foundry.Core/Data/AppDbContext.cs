using Foundry.Core.Models;
using Foundry.Core.Models.Analytics;
using Foundry.Core.Models.Build;
using Foundry.Core.Models.Catalog;
using Foundry.Core.Models.Discord;
using Foundry.Core.Models.Settings;
using Foundry.Core.Models.Support;
using Foundry.Core.Models.WhiteLabel;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Data;

/// <summary>
/// Single application context holding both the ASP.NET Identity tables and the
/// Forge application tables (<see cref="CoinRequest"/>, <see cref="BuildArtifact"/>,
/// <see cref="PaymentRecord"/>) in one self-contained SQLite database.
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext(options)
{
    public DbSet<CoinRequest> CoinRequests => Set<CoinRequest>();
    public DbSet<BuildArtifact> BuildArtifacts => Set<BuildArtifact>();
    public DbSet<BuildRun> BuildRuns => Set<BuildRun>();
    public DbSet<RemoteServer> RemoteServers => Set<RemoteServer>();
    public DbSet<CloudAgentSecret> CloudAgentSecrets => Set<CloudAgentSecret>();
    public DbSet<BackfillTask> BackfillTasks => Set<BackfillTask>();
    public DbSet<BoxCostEntry> BoxCostEntries => Set<BoxCostEntry>();
    public DbSet<PaymentRecord> PaymentRecords => Set<PaymentRecord>();
    public DbSet<PaymentIntent> PaymentIntents => Set<PaymentIntent>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<CoinVariant> CoinVariants => Set<CoinVariant>();
    public DbSet<Reseller> Resellers => Set<Reseller>();
    public DbSet<CreditLedgerEntry> CreditLedgerEntries => Set<CreditLedgerEntry>();
    public DbSet<ApiIdempotencyRecord> ApiIdempotencyRecords => Set<ApiIdempotencyRecord>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<TicketMessage> TicketMessages => Set<TicketMessage>();
    public DbSet<NewsletterSubscriber> NewsletterSubscribers => Set<NewsletterSubscriber>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<DiscordUserLink> DiscordUserLinks => Set<DiscordUserLink>();

    // ---- First-party visitor/user analytics + session replay (ported from TSGBWebsite) ----
    public DbSet<AnalyticsSession> AnalyticsSessions => Set<AnalyticsSession>();
    public DbSet<AnalyticsRequest> AnalyticsRequests => Set<AnalyticsRequest>();
    public DbSet<AnalyticsPageView> AnalyticsPageViews => Set<AnalyticsPageView>();
    public DbSet<AnalyticsEvent> AnalyticsEvents => Set<AnalyticsEvent>();
    public DbSet<AnalyticsPerformance> AnalyticsPerformances => Set<AnalyticsPerformance>();
    public DbSet<AnalyticsError> AnalyticsErrors => Set<AnalyticsError>();
    public DbSet<AnalyticsLogin> AnalyticsLogins => Set<AnalyticsLogin>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<CoinRequest>(e =>
        {
            e.Property(c => c.Status).HasConversion<string>();
            e.Property(c => c.Tier).HasConversion<string>();
            e.HasIndex(c => c.OwnerUserId);
            // Supports the BuildWorker claim: filter Queued, order priority-first then oldest.
            e.HasIndex(c => new { c.Status, c.IsPriority, c.CreatedUtc });
            e.HasMany(c => c.Artifacts)
                .WithOne(a => a.CoinRequest!)
                .HasForeignKey(a => a.CoinRequestId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(c => c.Payments)
                .WithOne(p => p.CoinRequest!)
                .HasForeignKey(p => p.CoinRequestId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(c => c.Runs)
                .WithOne()
                .HasForeignKey(b => b.CoinRequestId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<BuildRun>(e =>
        {
            // Match how CoinRequest.Status is stored  -  enum as string for readable rows.
            e.Property(b => b.Outcome).HasConversion<string>();
            e.HasIndex(b => b.CoinRequestId);
        });

        builder.Entity<RemoteServer>(e =>
        {
            // Enums as strings for readable rows, matching the rest of the schema.
            e.Property(s => s.Kind).HasConversion<string>();
            e.Property(s => s.Status).HasConversion<string>();
            e.HasIndex(s => s.Name).IsUnique();
            e.HasIndex(s => s.AgentId);
        });

        builder.Entity<BackfillTask>(e =>
        {
            // Enums as strings for readable rows, matching the rest of the schema.
            e.Property(t => t.Kind).HasConversion<string>();
            e.Property(t => t.Status).HasConversion<string>();
            // Supports the BackfillQueue claim: filter runnable (Status) oldest-first, and release-by-agent.
            e.HasIndex(t => new { t.Status, t.CreatedUtc });
            e.HasIndex(t => t.ClaimedByAgentId);
            // P11 day-ahead planner: idempotency lookup by stable occurrence key.
            e.HasIndex(t => t.OccurrenceKey);
        });

        builder.Entity<BoxCostEntry>(e =>
        {
            // Job class enum as a string for readable rows, matching the rest of the schema.
            e.Property(c => c.JobClass).HasConversion<string>();
            // Money columns stored as TEXT to avoid any binary float representation (matching Order/Payment).
            e.Property(c => c.HourlyRate).HasColumnType("TEXT");
            e.Property(c => c.ComputedCost).HasColumnType("TEXT");
            // The ledger keys on box id (open/close lookup) and queries the open lines + time windows.
            e.HasIndex(c => c.CloudBoxId);
            e.HasIndex(c => c.StartedUtc);
            e.HasIndex(c => c.EndedUtc);
        });

        builder.Entity<CloudAgentSecret>(e =>
        {
            // AgentId is the string PK (the Hello-frame identity); the box id is indexed for the reaper's
            // teardown-by-box lookup.
            e.HasKey(s => s.AgentId);
            e.HasIndex(s => s.CloudBoxId);
        });

        builder.Entity<PaymentRecord>(e =>
            e.Property(p => p.Amount).HasColumnType("TEXT"));

        builder.Entity<PaymentIntent>(e =>
        {
            e.Property(p => p.Status).HasConversion<string>();
            e.Property(p => p.Coin).HasConversion<string>();
            e.HasIndex(p => p.CoinRequestId);
            e.HasIndex(p => p.Status);
            // At most ONE active (AwaitingDeposit) intent may hold a given receive address. This
            // unique FILTERED index is the real guard against the allocation race (two checkouts being
            // handed the same address); settled/expired/cancelled rows are excluded so an address can be
            // reused once freed. (Status is stored as its string name via the conversion above.)
            e.HasIndex(p => p.Address)
                .HasDatabaseName("UX_PaymentIntents_ActiveAddress")
                .IsUnique()
                .HasFilter("\"Status\" = 'AwaitingDeposit'");
            e.HasIndex(p => p.OrderId);
            e.HasOne(p => p.CoinRequest)
                .WithMany()
                .HasForeignKey(p => p.CoinRequestId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Order)
                .WithMany()
                .HasForeignKey(p => p.OrderId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Order>(e =>
        {
            e.Property(o => o.Status).HasConversion<string>();
            e.Property(o => o.ProductCode).HasConversion<string>();
            e.Property(o => o.MaintenancePlan).HasConversion<string>();
            e.Property(o => o.Coin).HasConversion<string>();
            e.Property(o => o.RefundStatus).HasConversion<string>();
            e.Property(o => o.RefundCoin).HasConversion<string>();
            e.Property(o => o.CustomFlavour).HasConversion<string>();
            // Money columns: GBP decimals stored as TEXT to avoid any binary float representation.
            e.Property(o => o.SubtotalGbp).HasColumnType("TEXT");
            e.Property(o => o.TotalGbp).HasColumnType("TEXT");
            e.Property(o => o.BtcGbpRateUsed).HasColumnType("TEXT");
            e.HasIndex(o => o.OwnerUserId);
            e.HasIndex(o => o.Status);
            e.HasIndex(o => o.OrderNumber).IsUnique();
            e.HasIndex(o => o.CoinRequestId);
            // Supports the CoinUpdateScheduler claim: filter due scheduled-update orders cheaply.
            e.HasIndex(o => new { o.Status, o.MaintenancePlan, o.NextUpdateDueUtc });
            e.HasOne(o => o.CoinRequest)
                .WithMany()
                .HasForeignKey(o => o.CoinRequestId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Product>(e =>
        {
            e.Property(p => p.Category).HasConversion<string>();
            e.Property(p => p.BillingPeriod).HasConversion<string>();
            // Money column stored as TEXT, matching the Order GBP columns.
            e.Property(p => p.PriceGbp).HasColumnType("TEXT");
            e.HasIndex(p => p.Code).IsUnique();
        });

        builder.Entity<CoinVariant>(e =>
        {
            e.Property(v => v.Family).HasConversion<string>();
            e.HasIndex(v => v.VariantNo).IsUnique();
        });

        builder.Entity<Reseller>(e =>
        {
            e.HasIndex(r => r.ApiKeyId).IsUnique();
            e.HasIndex(r => r.OwnerUserId).IsUnique();
            e.HasMany(r => r.Ledger)
                .WithOne(l => l.Reseller!)
                .HasForeignKey(l => l.ResellerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CreditLedgerEntry>(e =>
        {
            e.Property(l => l.Kind).HasConversion<string>();
            e.HasIndex(l => l.ResellerId);
            e.HasIndex(l => l.CreatedUtc);
            // One ledger entry of a given Kind per related order  -  the durable double-grant / double-
            // spend guard for credit-pack settlement. Filtered to order-linked rows so manual
            // adjustments (RelatedOrderId NULL) are unconstrained.
            e.HasIndex(l => new { l.ResellerId, l.Kind, l.RelatedOrderId })
                .HasDatabaseName("UX_CreditLedger_ResellerKindOrder")
                .IsUnique()
                .HasFilter("\"RelatedOrderId\" IS NOT NULL");
        });

        builder.Entity<ApiIdempotencyRecord>(e =>
        {
            e.HasIndex(r => new { r.ResellerId, r.IdempotencyKey }).IsUnique();
        });

        builder.Entity<Ticket>(e =>
        {
            e.Property(t => t.Type).HasConversion<string>();
            e.Property(t => t.Status).HasConversion<string>();
            e.HasIndex(t => t.OwnerUserId);
            e.HasIndex(t => t.Status);
            e.HasIndex(t => t.OrderId);
            e.HasIndex(t => t.CoinRequestId);
            e.HasMany(t => t.Messages)
                .WithOne(m => m.Ticket!)
                .HasForeignKey(m => m.TicketId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<TicketMessage>(e =>
        {
            e.HasIndex(m => m.TicketId);
            e.HasIndex(m => m.CreatedUtc);
        });

        builder.Entity<NewsletterSubscriber>(e =>
        {
            // Email is stored normalised to lower-case; the unique index stops double-subscribes.
            e.HasIndex(s => s.Email).IsUnique();
        });

        builder.Entity<AppSetting>(e =>
        {
            // One row per config key; the unique index makes upsert-by-key safe.
            e.HasIndex(s => s.Key).IsUnique();
        });

        builder.Entity<DiscordUserLink>(e =>
        {
            // UserId is the string PK (the AspNetUsers.Id); one link per user. The unique index on the
            // Discord snowflake stops two accounts claiming the same Discord identity.
            e.HasKey(l => l.UserId);
            e.HasIndex(l => l.DiscordUserId).IsUnique();
        });

        // ---- Analytics: index every SessionId + timestamp column so the admin
        // reporting queries (per-session detail, time-windowed dashboards, user
        // unification by VisitorId/UserId) stay cheap on SQLite. GUID PK is stored
        // as TEXT and the long PKs as INTEGER autoincrement by EF's SQLite defaults.
        builder.Entity<AnalyticsSession>(e =>
        {
            e.HasIndex(s => s.VisitorId);
            e.HasIndex(s => s.UserId);
            e.HasIndex(s => s.StartedUtc);
        });
        builder.Entity<AnalyticsRequest>(e =>
        {
            e.HasIndex(r => r.SessionId);
            e.HasIndex(r => r.StartedUtc);
        });
        builder.Entity<AnalyticsPageView>(e =>
        {
            e.HasIndex(p => p.SessionId);
            e.HasIndex(p => p.VisitedUtc);
        });
        builder.Entity<AnalyticsEvent>(e =>
        {
            e.HasIndex(ev => ev.SessionId);
            e.HasIndex(ev => ev.OccurredUtc);
        });
        builder.Entity<AnalyticsPerformance>(e =>
        {
            e.HasIndex(p => p.SessionId);
            e.HasIndex(p => p.RecordedUtc);
        });
        builder.Entity<AnalyticsError>(e =>
        {
            e.HasIndex(er => er.SessionId);
            e.HasIndex(er => er.OccurredUtc);
        });
        builder.Entity<AnalyticsLogin>(e =>
        {
            e.HasIndex(l => l.SessionId);
            e.HasIndex(l => l.OccurredUtc);
        });
    }
}
