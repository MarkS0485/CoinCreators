using CoinCreatorsWebsite.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Data;

/// <summary>
/// Single application context holding both the ASP.NET Identity tables and the
/// CoinCreators application tables (<see cref="CoinRequest"/>, <see cref="BuildArtifact"/>,
/// <see cref="PaymentRecord"/>) in one self-contained SQLite database.
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext(options)
{
    public DbSet<CoinRequest> CoinRequests => Set<CoinRequest>();
    public DbSet<BuildArtifact> BuildArtifacts => Set<BuildArtifact>();
    public DbSet<PaymentRecord> PaymentRecords => Set<PaymentRecord>();
    public DbSet<PaymentIntent> PaymentIntents => Set<PaymentIntent>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<CoinRequest>(e =>
        {
            e.Property(c => c.Status).HasConversion<string>();
            e.Property(c => c.Tier).HasConversion<string>();
            e.HasIndex(c => c.OwnerUserId);
            e.HasMany(c => c.Artifacts)
                .WithOne(a => a.CoinRequest!)
                .HasForeignKey(a => a.CoinRequestId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(c => c.Payments)
                .WithOne(p => p.CoinRequest!)
                .HasForeignKey(p => p.CoinRequestId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PaymentRecord>(e =>
            e.Property(p => p.Amount).HasColumnType("TEXT"));

        builder.Entity<PaymentIntent>(e =>
        {
            e.Property(p => p.Status).HasConversion<string>();
            e.HasIndex(p => p.CoinRequestId);
            e.HasIndex(p => p.Status);
            e.HasIndex(p => p.Address);
            e.HasOne(p => p.CoinRequest)
                .WithMany()
                .HasForeignKey(p => p.CoinRequestId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
