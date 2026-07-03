using System.Globalization;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Support;
using Foundry.Core.Models.WhiteLabel;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PriceBook = global::Foundry.Core.Models.Pricing;

// CA5394: this DEVELOPMENT-ONLY seeder uses a fixed-seed System.Random to generate reproducible fake
// demo data. It is never used for anything security-sensitive (tokens, secrets, nonces), so the
// "insecure randomness" rule does not apply across this file.
#pragma warning disable CA5394

namespace Foundry.Core.Services.Startup;

/// <summary>
/// DEVELOPMENT-ONLY demo-data seeder. Populates every domain table up to a minimum row count
/// (<see cref="TargetRows"/>) with realistic, internally-consistent fake data so the admin / data
/// pages (DataTables) look populated while building the UI. Runs once at boot, AFTER the schema
/// seeders (<c>AdminSeeder</c>, <c>CatalogSeeder</c>, <c>WhitelabelRoleSeeder</c>), scoped like the
/// other hosted services, and never throws out of the host  -  a failure in one table is logged and
/// the rest continue.
///
/// <para>Determinism: a fixed-seed <see cref="Random"/> makes every run reproducible.</para>
///
/// <para>Idempotency / top-up: for each table it counts existing rows and inserts only
/// <c>max(0, TargetRows - count)</c> more, so re-running on every startup is safe and never
/// balloons the data. Each table is guarded independently.</para>
///
/// <para>Development-only enforcement: registered in <c>Program.cs</c> only when
/// <c>IsDevelopment()</c>, AND it re-checks <see cref="IHostEnvironment.IsDevelopment"/> inside
/// <see cref="StartAsync"/> and no-ops otherwise. It can NEVER seed in Production.</para>
///
/// <para>Tables intentionally NOT padded to 100, and why:
/// <list type="bullet">
/// <item><b>Products</b> / <b>CoinVariants</b>  -  a deliberately fixed catalogue owned by
/// <c>CatalogSeeder</c> (price-book SKUs + the 62 coin variants). Padding with junk would corrupt a
/// machine-readable source of record; demo orders/requests reference the REAL catalogue instead.</item>
/// <item><b>PaymentRecord</b>  -  a dormant legacy payment seam (superseded by <c>PaymentIntent</c>).
/// Still seeded to <see cref="TargetRows"/> for table fullness, but it is not a primary surface.</item>
/// <item>ASP.NET <b>roles</b> / role-claims / <b>__EFMigrationsHistory</b> / DataProtection keys  -
/// framework/lookup tables that are nonsensical at 100 rows; seeded only as the FKs require.</item>
/// </list></para>
/// </summary>
public sealed class DevDataSeeder(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    IConfiguration config,
    ILogger<DevDataSeeder> logger) : IHostedService
{
    /// <summary>Minimum rows every domain table is topped up to.</summary>
    private const int TargetRows = 100;

    /// <summary>Number of demo identity users to ensure exist (owners are distributed across these).</summary>
    private const int DemoUserCount = 120;

    /// <summary>Known dev password for every demo user. Meets the default Identity policy.</summary>
    private const string DemoPassword = "DevSeed!2026";

    /// <summary>Fixed RNG seed so every run produces the same data.</summary>
    private const int RandomSeed = 20260609;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Development-only  -  belt-and-braces in case the registration guard is ever removed.
        if (!environment.IsDevelopment())
        {
            logger.LogInformation("DevDataSeeder skipped: not the Development environment.");
            return;
        }

        // Opt-out for clean-install / factory-default testing. Demo data seeds by DEFAULT in
        // Development; set SeedDevData=false (config) or SEED_DEV_DATA=false (env) to get a pristine
        // DB (schema + catalogue/settings/admin only, no fake users/orders/payments).
        var seedDevData = !(config.GetValue<bool?>("SeedDevData") == false
            || string.Equals(Environment.GetEnvironmentVariable("SEED_DEV_DATA"), "false", StringComparison.OrdinalIgnoreCase));
        if (!seedDevData)
        {
            logger.LogInformation("DevDataSeeder skipped: SeedDevData=false (clean-install mode)  -  no demo data seeded.");
            return;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();

            var rng = new Random(RandomSeed);
            var summary = new List<string>();

            // 1) Users first  -  almost everything references an OwnerUserId. Reuse existing users too.
            var userIds = await SeedUsersAsync(userManager, summary, cancellationToken);
            if (userIds.Count == 0)
            {
                logger.LogWarning("DevDataSeeder: no demo users available; skipping dependent tables.");
                return;
            }

            // 2) FK-safe order: resellers -> ledger; coin requests -> artifacts/payments/intents;
            //    orders; payment intents; tickets -> messages; idempotency; newsletter.
            var resellerIds = await TopUpAsync(db, "Resellers", db.Resellers,
                count => SeedResellers(db, userIds, count, rng), summary, cancellationToken);

            await TopUpAsync(db, "CreditLedgerEntries", db.CreditLedgerEntries,
                count => SeedCreditLedger(db, resellerIds, count, rng), summary, cancellationToken);

            var coinRequestIds = await TopUpAsync(db, "CoinRequests", db.CoinRequests,
                count => SeedCoinRequests(db, userIds, count, rng), summary, cancellationToken);

            await TopUpAsync(db, "BuildArtifacts", db.BuildArtifacts,
                count => SeedBuildArtifacts(db, coinRequestIds, count, rng), summary, cancellationToken);

            await TopUpAsync(db, "PaymentRecords", db.PaymentRecords,
                count => SeedPaymentRecords(db, coinRequestIds, count, rng), summary, cancellationToken);

            var orderIds = await TopUpAsync(db, "Orders", db.Orders,
                count => SeedOrders(db, userIds, coinRequestIds, resellerIds, count, rng), summary, cancellationToken);

            await TopUpAsync(db, "PaymentIntents", db.PaymentIntents,
                count => SeedPaymentIntents(db, userIds, coinRequestIds, orderIds, count, rng), summary, cancellationToken);

            var ticketIds = await TopUpAsync(db, "Tickets", db.Tickets,
                count => SeedTickets(db, userIds, orderIds, coinRequestIds, count, rng), summary, cancellationToken);

            await TopUpAsync(db, "TicketMessages", db.TicketMessages,
                count => SeedTicketMessages(db, ticketIds, userIds, count, rng), summary, cancellationToken);

            await TopUpAsync(db, "ApiIdempotencyRecords", db.ApiIdempotencyRecords,
                count => SeedIdempotency(db, resellerIds, coinRequestIds, count, rng), summary, cancellationToken);

            await TopUpAsync(db, "NewsletterSubscribers", db.NewsletterSubscribers,
                count => SeedNewsletter(db, count, rng), summary, cancellationToken);

            logger.LogInformation("DevDataSeeder complete  -  {Summary}.", string.Join("; ", summary));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "DevDataSeeder failed; the site will start without (full) demo data.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // ---- Top-up driver ------------------------------------------------------

    /// <summary>
    /// Tops <paramref name="set"/> up to <see cref="TargetRows"/>: counts existing rows, asks
    /// <paramref name="generate"/> for exactly the shortfall, saves, and returns the FULL set of ids
    /// (existing + new) for use as parent keys. A failure is logged and an empty list returned so the
    /// remaining tables still seed. <paramref name="generate"/> only adds entities  -  it never saves.
    /// </summary>
    private async Task<List<int>> TopUpAsync<TEntity>(
        AppDbContext db,
        string tableName,
        DbSet<TEntity> set,
        Func<int, IReadOnlyList<TEntity>> generate,
        List<string> summary,
        CancellationToken ct)
        where TEntity : class
    {
        try
        {
            var existing = await set.CountAsync(ct);
            var shortfall = Math.Max(0, TargetRows - existing);
            var added = 0;

            if (shortfall > 0)
            {
                var rows = generate(shortfall);
                await set.AddRangeAsync(rows, ct);
                await db.SaveChangesAsync(ct);
                added = rows.Count;
            }

            summary.Add($"{tableName}: +{added} (now {existing + added})");
            return await set.Select(e => EF.Property<int>(e, "Id")).ToListAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "DevDataSeeder: seeding {Table} failed; continuing with remaining tables.", tableName);
            summary.Add($"{tableName}: FAILED");
            return [];
        }
    }

    // ---- Users --------------------------------------------------------------

    /// <summary>
    /// Ensures at least <see cref="DemoUserCount"/> confirmed demo users exist (emails
    /// <c>demo0001@example.test</c>...), creating only the shortfall. Returns the ids of ALL users
    /// (demo + any pre-existing real accounts) so ownership is distributed across the whole user base.
    /// </summary>
    private async Task<List<string>> SeedUsersAsync(
        UserManager<IdentityUser> userManager,
        List<string> summary,
        CancellationToken ct)
    {
        var created = 0;
        for (var i = 1; i <= DemoUserCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var email = $"demo{i:D4}@example.test";
            if (await userManager.FindByEmailAsync(email) is not null)
            {
                continue;
            }

            var user = new IdentityUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
            };
            var result = await userManager.CreateAsync(user, DemoPassword);
            if (result.Succeeded)
            {
                created++;
            }
            else
            {
                logger.LogWarning("DevDataSeeder: could not create demo user {Email}: {Errors}",
                    email, string.Join("; ", result.Errors.Select(e => e.Description)));
            }
        }

        var allIds = await userManager.Users.Select(u => u.Id).ToListAsync(ct);
        summary.Add($"Users: +{created} demo (now {allIds.Count} total)");
        return allIds;
    }

    // ---- Domain generators (add-only; never save) ---------------------------

    private static List<Reseller> SeedResellers(AppDbContext db, List<string> userIds, int count, Random rng)
    {
        // One reseller per user (OwnerUserId is unique). Use users not already linked to a reseller.
        var usedOwners = db.Resellers.Select(r => r.OwnerUserId).ToHashSet();
        var available = userIds.Where(id => !usedOwners.Contains(id)).ToList();
        Shuffle(available, rng);

        var list = new List<Reseller>();
        for (var i = 0; i < count && i < available.Count; i++)
        {
            var created = RecentUtc(rng, 365);
            list.Add(new Reseller
            {
                OwnerUserId = available[i],
                BusinessName = $"{Pick(Companies, rng)} {Pick(CompanySuffixes, rng)}",
                ApiKeyId = $"cck_{Hex(rng, 24)}",
                ApiSecretProtected = $"devseed-protected-{Hex(rng, 40)}",
                DiscountPercent = Pick(new[] { 20, 25, 30, 35, 40 }, rng),
                TokenBalance = rng.Next(0, 500),
                Active = rng.Next(100) < 85,
                CreatedUtc = created,
                LastSeenUtc = rng.Next(100) < 70 ? created.AddDays(rng.Next(0, 200)) : null,
            });
        }
        return list;
    }

    private static List<CreditLedgerEntry> SeedCreditLedger(AppDbContext db, List<int> resellerIds, int count, Random rng)
    {
        var list = new List<CreditLedgerEntry>();
        if (resellerIds.Count == 0)
        {
            return list;
        }

        // Track a running balance per reseller so BalanceAfter is internally consistent.
        var balances = new Dictionary<int, int>();
        for (var i = 0; i < count; i++)
        {
            var resellerId = Pick(resellerIds, rng);
            var balance = balances.TryGetValue(resellerId, out var b) ? b : 0;

            var kind = Weighted(rng, (CreditLedgerKind.Purchase, 45), (CreditLedgerKind.Spend, 40),
                (CreditLedgerKind.Refund, 8), (CreditLedgerKind.AdminAdjust, 7));

            int delta = kind switch
            {
                CreditLedgerKind.Purchase => rng.Next(10, 200),
                CreditLedgerKind.Refund => rng.Next(1, 5),
                CreditLedgerKind.AdminAdjust => rng.Next(-20, 21),
                _ => -Math.Max(1, Math.Min(balance, 1)), // Spend: one token, never below zero
            };

            checked { balance += delta; }
            if (balance < 0)
            {
                balance = 0;
            }
            balances[resellerId] = balance;

            list.Add(new CreditLedgerEntry
            {
                ResellerId = resellerId,
                Delta = delta,
                Kind = kind,
                BalanceAfter = balance,
                Notes = kind switch
                {
                    CreditLedgerKind.Purchase => $"Credit pack {Hex(rng, 6)}",
                    CreditLedgerKind.Spend => "API build",
                    CreditLedgerKind.Refund => "Failed-build refund",
                    _ => "Manual adjustment",
                },
                CreatedUtc = RecentUtc(rng, 180),
            });
        }
        return list;
    }

    private static List<CoinRequest> SeedCoinRequests(AppDbContext db, List<string> userIds, int count, Random rng)
    {
        var list = new List<CoinRequest>();
        for (var i = 0; i < count; i++)
        {
            var (name, ticker) = CoinNameTicker(rng);
            var tier = Weighted(rng, (CoinTier.Demo, 60), (CoinTier.Paid, 40));
            var status = Weighted(rng,
                (CoinRequestStatus.Ready, 35),
                (CoinRequestStatus.Queued, 15),
                (CoinRequestStatus.Building, 8),
                (CoinRequestStatus.Submitted, 15),
                (CoinRequestStatus.AwaitingPayment, 10),
                (CoinRequestStatus.Failed, 9),
                (CoinRequestStatus.Expired, 8));
            var created = RecentUtc(rng, 180);
            var algo = Pick(Algorithms, rng);

            var ready = status is CoinRequestStatus.Ready;
            var failed = status is CoinRequestStatus.Failed;
            var building = status is CoinRequestStatus.Building or CoinRequestStatus.Ready or CoinRequestStatus.Failed;

            list.Add(new CoinRequest
            {
                OwnerUserId = Pick(userIds, rng),
                CreatedUtc = created,
                Name = name,
                Ticker = ticker,
                PszTimestamp = $"{name} genesis  -  {created:yyyy-MM-dd}",
                Tier = tier,
                Algorithm = algo,
                GenesisRewardSatoshis = (long)rng.Next(1, 100) * PriceBook.SatoshisPerBtc / 2,
                BlockSpacingSeconds = Pick(new[] { 60, 120, 150, 300, 600 }, rng),
                MaxSupply = (long)rng.Next(1, 999) * 1_000_000,
                DifficultyAlgo = Pick(new[] { "DGW", "LWMA", "DAA", "KGW" }, rng),
                RandomBlocks = rng.Next(100) < 20,
                NetworkPortsJson = $$"""{"p2p":{{rng.Next(8000, 9999)}},"rpc":{{rng.Next(10000, 19999)}}}""",
                RecipeJson = $$"""{"name":"{{name}}","ticker":"{{ticker}}","algorithm":"{{algo}}","tier":"{{tier}}"}""",
                Status = status,
                IsPriority = rng.Next(100) < 15,
                RetryAllowedFree = failed && rng.Next(100) < 50,
                RepoUrl = ready ? $"https://github.com/foundry-demo/{ticker.ToLowerInvariant()}-{Hex(rng, 4)}" : null,
                RepoAccessGranted = ready && rng.Next(100) < 70,
                BuildLog = building ? $"assemble -> validate -> base tree -> generate -> zip\nmined genesis {Hex(rng, 16)}" : null,
                LastBuildError = failed ? Pick(BuildErrors, rng) : null,
                BuildStartedUtc = building ? created.AddMinutes(rng.Next(1, 1440)) : null,
                BuildFinishedUtc = (ready || failed) ? created.AddMinutes(rng.Next(1441, 2880)) : null,
                BuildAttempts = building ? rng.Next(1, 4) : 0,
            });
        }
        return list;
    }

    private static List<BuildArtifact> SeedBuildArtifacts(AppDbContext db, List<int> coinRequestIds, int count, Random rng)
    {
        var list = new List<BuildArtifact>();
        // Prefer Ready requests; fall back to any so we can still reach the target.
        var readyIds = db.CoinRequests
            .Where(c => c.Status == CoinRequestStatus.Ready)
            .Select(c => c.Id)
            .ToList();
        var pool = readyIds.Count > 0 ? readyIds : coinRequestIds;
        if (pool.Count == 0)
        {
            return list;
        }

        for (var i = 0; i < count; i++)
        {
            var reqId = Pick(pool, rng);
            var created = RecentUtc(rng, 120);
            var ticker = $"coin{reqId}";
            list.Add(new BuildArtifact
            {
                CoinRequestId = reqId,
                FileName = $"{ticker}-{Hex(rng, 6)}.zip",
                RelativePath = $"{reqId}/{ticker}-{Hex(rng, 6)}.zip",
                SizeBytes = (long)rng.Next(4, 480) * 1024 * 1024,
                CreatedUtc = created,
                ExpiresUtc = rng.Next(100) < 60 ? created.AddDays(PriceBook.DemoExpiryDays) : null,
            });
        }
        return list;
    }

    private static List<PaymentRecord> SeedPaymentRecords(AppDbContext db, List<int> coinRequestIds, int count, Random rng)
    {
        var list = new List<PaymentRecord>();
        if (coinRequestIds.Count == 0)
        {
            return list;
        }

        for (var i = 0; i < count; i++)
        {
            var success = rng.Next(100) < 80;
            list.Add(new PaymentRecord
            {
                CoinRequestId = Pick(coinRequestIds, rng),
                Provider = Pick(new[] { "FreeDemo", "BtcPool", "LtcPool" }, rng),
                Amount = Math.Round((decimal)rng.NextDouble() * 500m, 2),
                Status = success ? "Succeeded" : Pick(new[] { "Failed", "Expired", "Cancelled" }, rng),
                CreatedUtc = RecentUtc(rng, 180),
            });
        }
        return list;
    }

    private static List<Order> SeedOrders(
        AppDbContext db, List<string> userIds, List<int> coinRequestIds, List<int> resellerIds, int count, Random rng)
    {
        var list = new List<Order>();

        // Continue the CG-{year}-{0000} sequence after whatever already exists, so OrderNumber stays unique.
        var year = DateTime.UtcNow.Year;
        var prefix = $"CG-{year}-";
        var seq = db.Orders
            .Where(o => o.OrderNumber.StartsWith(prefix))
            .Select(o => o.OrderNumber)
            .AsEnumerable()
            .Select(n => int.TryParse(n.AsSpan(prefix.Length), out var v) ? v : 0)
            .DefaultIfEmpty(0)
            .Max();

        for (var i = 0; i < count; i++)
        {
            seq++;
            var orderNumber = $"{prefix}{seq:D4}";
            var product = Weighted(rng,
                (ProductCode.Demo, 30), (ProductCode.Mirror, 20), (ProductCode.Custom, 25),
                (ProductCode.CreditPack, 10), (ProductCode.CustomWallet, 9), (ProductCode.CustomFullSuite, 6));

            var (subtotal, mods, tokenQty, custom, flavour) = PriceFor(product, rng);
            var maintenance = Weighted(rng,
                (MaintenancePlan.None, 50), (MaintenancePlan.Monthly, 25),
                (MaintenancePlan.Weekly, 15), (MaintenancePlan.Daily, 10));
            var maintenanceGbp = maintenance switch
            {
                MaintenancePlan.Weekly => 100m,
                MaintenancePlan.Daily => 400m,
                _ => 0m,
            };
            var total = subtotal + maintenanceGbp;

            var status = Weighted(rng,
                (OrderStatus.Paid, 55), (OrderStatus.AwaitingPayment, 20),
                (OrderStatus.Draft, 15), (OrderStatus.Cancelled, 10));
            var paid = status is OrderStatus.Paid;

            var coin = Weighted(rng, (PaymentCoin.Bitcoin, 75), (PaymentCoin.Litecoin, 25));
            var rate = coin is PaymentCoin.Bitcoin ? PriceBook.GbpPerBtc : 60m;
            var expectedSats = total > 0m
                ? (long)decimal.Round(total / rate * PriceBook.SatoshisPerBtc, MidpointRounding.AwayFromZero)
                : 0L;

            var created = RecentUtc(rng, 180);
            var isCreditPack = product is ProductCode.CreditPack;
            var refundStatus = paid
                ? Weighted(rng, (RefundStatus.None, 85), (RefundStatus.Requested, 7),
                    (RefundStatus.Approved, 5), (RefundStatus.Paid, 3))
                : RefundStatus.None;

            var order = new Order
            {
                OrderNumber = orderNumber,
                OwnerUserId = Pick(userIds, rng),
                CoinRequestId = (!isCreditPack && coinRequestIds.Count > 0 && rng.Next(100) < 80)
                    ? Pick(coinRequestIds, rng) : null,
                CreatedUtc = created,
                ProductCode = product,
                ModificationCount = mods,
                TokenQuantity = tokenQty,
                ResellerId = (isCreditPack && resellerIds.Count > 0) ? Pick(resellerIds, rng) : null,
                MaintenancePlan = maintenance,
                SubtotalGbp = subtotal,
                TotalGbp = total,
                Currency = "GBP",
                Status = status,
                Coin = coin,
                BtcGbpRateUsed = total > 0m ? rate : 0m,
                ExpectedSatoshis = expectedSats,
                PaidUtc = paid ? created.AddHours(rng.Next(1, 72)) : null,
                TxId = paid ? Hex(rng, 64) : null,
                InvoiceNumber = $"INV-{year}-{seq:D4}",
                ReceiptNumber = paid ? $"RCP-{year}-{seq:D4}" : null,
                RefundStatus = refundStatus,
                RefundCoin = coin,
                RefundAmountSatoshis = refundStatus is RefundStatus.Approved or RefundStatus.Paid ? expectedSats : 0L,
                RefundTxId = refundStatus is RefundStatus.Paid ? Hex(rng, 64) : null,
                RefundedUtc = refundStatus is RefundStatus.Paid ? created.AddDays(rng.Next(1, 30)) : null,
                IsCustom = custom,
                CustomFlavour = flavour,
                UpdateSessionsTotal = custom ? PriceBook.CustomWalletUpdateSessions : 0,
                UpdateSessionsUsed = custom ? rng.Next(0, PriceBook.CustomWalletUpdateSessions + 1) : 0,
                SupportUntilUtc = custom && paid ? created.AddDays(PriceBook.CustomSupportDays) : null,
            };

            // Lines + canonical Flags string built by the entity's own producers (kept consistent).
            order.SetLines([new OrderLine
            {
                Description = $"{product} build",
                UnitGbp = subtotal,
                Qty = 1,
                LineGbp = subtotal,
            }]);
            order.Flags = order.BuildFlags();

            list.Add(order);
        }
        return list;
    }

    private static List<PaymentIntent> SeedPaymentIntents(
        AppDbContext db, List<string> userIds, List<int> coinRequestIds, List<int> orderIds, int count, Random rng)
    {
        var list = new List<PaymentIntent>();

        // Snapshot order facts so an intent's coin/amount/status stay consistent with its order.
        var orders = db.Orders
            .Select(o => new { o.Id, o.OwnerUserId, o.Coin, o.ExpectedSatoshis, o.Status, o.CoinRequestId })
            .ToList();

        for (var i = 0; i < count; i++)
        {
            var useOrder = orders.Count > 0 && rng.Next(100) < 85;
            var order = useOrder ? orders[rng.Next(orders.Count)] : null;

            var coin = order?.Coin ?? Weighted(rng, (PaymentCoin.Bitcoin, 75), (PaymentCoin.Litecoin, 25));
            var ownerId = order?.OwnerUserId ?? Pick(userIds, rng);

            // Mirror the order's settlement state where we have one.
            var status = order is not null
                ? order.Status switch
                {
                    OrderStatus.Paid => PaymentStatus.Paid,
                    OrderStatus.Cancelled => PaymentStatus.Cancelled,
                    _ => Weighted(rng, (PaymentStatus.AwaitingDeposit, 70), (PaymentStatus.Expired, 30)),
                }
                : Weighted(rng, (PaymentStatus.AwaitingDeposit, 40), (PaymentStatus.Paid, 35),
                    (PaymentStatus.Expired, 15), (PaymentStatus.Cancelled, 10));

            var expected = order is { ExpectedSatoshis: > 0 }
                ? order.ExpectedSatoshis
                : (long)rng.Next(1, 5000) * 100_000L;
            var paid = status is PaymentStatus.Paid;
            var received = paid ? expected + rng.Next(0, 5000) : (rng.Next(100) < 30 ? rng.Next(0, (int)Math.Min(expected, int.MaxValue)) : 0);

            var created = RecentUtc(rng, 120);
            var coinReqId = order?.CoinRequestId
                ?? (coinRequestIds.Count > 0 && rng.Next(100) < 70 ? Pick(coinRequestIds, rng) : null);

            list.Add(new PaymentIntent
            {
                CoinRequestId = coinReqId,
                OrderId = order?.Id,
                OwnerUserId = ownerId,
                Coin = coin,
                Address = FakeAddress(coin, rng),
                ExpectedSatoshis = expected,
                ReceivedSatoshis = received,
                Status = status,
                CreatedUtc = created,
                ExpiresUtc = created.AddHours(24),
                ConfirmedUtc = paid ? created.AddMinutes(rng.Next(10, 1440)) : null,
                ConfirmedTxId = paid ? Hex(rng, 64) : null,
            });
        }
        return list;
    }

    private static List<Ticket> SeedTickets(
        AppDbContext db, List<string> userIds, List<int> orderIds, List<int> coinRequestIds, int count, Random rng)
    {
        var list = new List<Ticket>();
        for (var i = 0; i < count; i++)
        {
            var type = Weighted(rng,
                (TicketType.General, 55), (TicketType.AvailabilityQuery, 30), (TicketType.RefundRequest, 15));
            var status = Weighted(rng,
                (TicketStatus.Open, 30), (TicketStatus.AwaitingCustomer, 20),
                (TicketStatus.Resolved, 30), (TicketStatus.Closed, 20));
            var created = RecentUtc(rng, 150);
            var resolved = status is TicketStatus.Resolved or TicketStatus.Closed;

            list.Add(new Ticket
            {
                OwnerUserId = Pick(userIds, rng),
                OrderId = (type is TicketType.RefundRequest && orderIds.Count > 0)
                    ? Pick(orderIds, rng)
                    : (orderIds.Count > 0 && rng.Next(100) < 40 ? Pick(orderIds, rng) : null),
                CoinRequestId = coinRequestIds.Count > 0 && rng.Next(100) < 40 ? Pick(coinRequestIds, rng) : null,
                Type = type,
                Status = status,
                Subject = Pick(TicketSubjects, rng),
                CreatedUtc = created,
                UpdatedUtc = created.AddHours(rng.Next(1, 240)),
                ResolvedUtc = resolved ? created.AddHours(rng.Next(2, 480)) : null,
            });
        }
        return list;
    }

    private static List<TicketMessage> SeedTicketMessages(
        AppDbContext db, List<int> ticketIds, List<string> userIds, int count, Random rng)
    {
        var list = new List<TicketMessage>();
        if (ticketIds.Count == 0)
        {
            return list;
        }

        // Map each ticket to its owner so the customer side of a thread is authored by the owner.
        var owners = db.Tickets.ToDictionary(t => t.Id, t => new { t.OwnerUserId, t.CreatedUtc });

        for (var i = 0; i < count; i++)
        {
            var ticketId = Pick(ticketIds, rng);
            var staff = rng.Next(100) < 45;
            var baseUtc = owners.TryGetValue(ticketId, out var info) ? info.CreatedUtc : RecentUtc(rng, 150);
            var ownerId = info?.OwnerUserId ?? Pick(userIds, rng);

            list.Add(new TicketMessage
            {
                TicketId = ticketId,
                AuthorUserId = staff ? Pick(userIds, rng) : ownerId,
                AuthorIsStaff = staff,
                Body = staff ? Pick(StaffReplies, rng) : Pick(CustomerMessages, rng),
                CreatedUtc = baseUtc.AddHours(rng.Next(0, 240)),
            });
        }
        return list;
    }

    private static List<ApiIdempotencyRecord> SeedIdempotency(
        AppDbContext db, List<int> resellerIds, List<int> coinRequestIds, int count, Random rng)
    {
        var list = new List<ApiIdempotencyRecord>();
        if (resellerIds.Count == 0 || coinRequestIds.Count == 0)
        {
            return list;
        }

        // Unique index is (ResellerId, IdempotencyKey); a fresh GUID per row keeps it unique.
        for (var i = 0; i < count; i++)
        {
            list.Add(new ApiIdempotencyRecord
            {
                ResellerId = Pick(resellerIds, rng),
                IdempotencyKey = Guid.NewGuid().ToString("N"),
                CoinRequestId = Pick(coinRequestIds, rng),
                CreatedUtc = RecentUtc(rng, 120),
            });
        }
        return list;
    }

    private static List<NewsletterSubscriber> SeedNewsletter(AppDbContext db, int count, Random rng)
    {
        var existing = db.NewsletterSubscribers.Select(s => s.Email).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<NewsletterSubscriber>();
        var n = 0;
        while (list.Count < count)
        {
            n++;
            var email = $"subscriber{n:D5}@example.test";
            if (!existing.Add(email))
            {
                continue;
            }
            list.Add(new NewsletterSubscriber
            {
                Email = email,
                CreatedUtc = RecentUtc(rng, 365),
                IsActive = rng.Next(100) < 90,
                SourcePage = Pick(new[] { "/Home/Index", "/Home/Pricing", "/Home/Terms", "/Catalog" }, rng),
            });
        }
        return list;
    }

    // ---- Pricing helper (consistent with Pricing.cs) ------------------------

    private static (decimal subtotal, int mods, int? tokenQty, bool custom, CustomFlavour flavour) PriceFor(
        ProductCode product, Random rng)
    {
        switch (product)
        {
            case ProductCode.Demo:
                return (0m, 0, null, false, CustomFlavour.None);
            case ProductCode.Mirror:
                return (PriceBook.MirrorGbp, 0, null, false, CustomFlavour.None);
            case ProductCode.Custom:
                var tier = PriceBook.ModificationTiers[rng.Next(PriceBook.ModificationTiers.Count)];
                return (tier.Gbp, tier.Modifications, null, false, CustomFlavour.None);
            case ProductCode.CreditPack:
                var qty = rng.Next(10, 200);
                return (qty * 4m, 0, qty, false, CustomFlavour.None);
            case ProductCode.CustomWallet:
                return (PriceBook.CustomWalletGbp, 0, null, true, CustomFlavour.WalletOnly);
            case ProductCode.CustomFullSuite:
                return (PriceBook.CustomFullSuiteGbp, 0, null, true, CustomFlavour.FullSuite);
            default:
                return (0m, 0, null, false, CustomFlavour.None);
        }
    }

    // ---- Fake-data primitives ----------------------------------------------

    private static readonly string[] Companies =
        ["Northwind", "Acme", "Globex", "Initech", "Umbra", "Stark", "Wayne", "Soylent",
         "Hooli", "Pied Piper", "Vandelay", "Cyberdyne", "Aperture", "BlueSun", "Tyrell"];

    private static readonly string[] CompanySuffixes =
        ["Holdings", "Digital", "Labs", "Trading", "Capital", "Ventures", "Systems", "Networks"];

    private static readonly string[] CoinPrefixes =
        ["Moon", "Star", "Quantum", "Hyper", "Neo", "Pixel", "Solar", "Crypto", "Turbo", "Nova",
         "Dark", "Lumen", "Vortex", "Echo", "Atlas", "Onyx", "Zephyr", "Cobalt", "Ember", "Flux"];

    private static readonly string[] CoinRoots =
        ["coin", "cash", "pay", "bit", "gold", "token", "chain", "ledger", "node", "dash"];

    private static readonly string[] Algorithms =
        ["sha256d", "scrypt", "x11", "x16r", "quark", "groestl", "lyra2rev2", "yescrypt"];

    private static readonly string[] BuildErrors =
        ["genesis mining timed out", "base tree checkout failed", "recipe validation error: invalid port range",
         "linker error in wallet build", "out-of-memory during compile"];

    private static readonly string[] TicketSubjects =
        ["Can you build a Dash fork with custom rewards?", "Refund request for my order",
         "Build failed  -  what next?", "Question about the Mirror tier", "Need help with my repo access",
         "Masternode collateral question", "Difficulty algorithm options?", "How long does delivery take?",
         "Custom Full Suite enquiry", "Litecoin payment not detected"];

    private static readonly string[] CustomerMessages =
        ["Hi, I'd like to know if this is possible before I order.", "My build seems stuck, can you check?",
         "Thanks for the quick reply  -  that works for me.", "I sent the payment, please confirm.",
         "Could you clarify the update sessions?", "Still waiting on repo access, any update?"];

    private static readonly string[] StaffReplies =
        ["Thanks for getting in touch  -  yes, that's supported.", "We've re-queued your build at no charge.",
         "Your payment has now cleared and the build is queued.", "Repo access has been granted, please check your email.",
         "Happy to help  -  could you share your order number?", "This has been resolved; let us know if anything else comes up."];

    private static (string name, string ticker) CoinNameTicker(Random rng)
    {
        var prefix = Pick(CoinPrefixes, rng);
        var root = Pick(CoinRoots, rng);
        var num = rng.Next(1, 99);
        var name = $"{prefix}{char.ToUpperInvariant(root[0])}{root[1..]} {num}";
        var ticker = $"{prefix[..Math.Min(3, prefix.Length)].ToUpperInvariant()}{num}";
        return (name, ticker);
    }

    private static string FakeAddress(PaymentCoin coin, Random rng)
    {
        // Clearly-fake bech32-shaped strings (test prefix, not spendable).
        const string charset = "qpzry9x8gf2tvdw0s3jn54khce6mua7l";
        var hrp = coin is PaymentCoin.Bitcoin ? "tb1q" : "tltc1q";
        var sb = new System.Text.StringBuilder(hrp);
        for (var i = 0; i < 38; i++)
        {
            sb.Append(charset[rng.Next(charset.Length)]);
        }
        return sb.ToString();
    }

    /// <summary>A UTC instant uniformly within the last <paramref name="days"/> days.</summary>
    private static DateTime RecentUtc(Random rng, int days)
        => DateTime.UtcNow.AddSeconds(-rng.Next(0, days * 24 * 3600));

    private static string Hex(Random rng, int length)
    {
        const string digits = "0123456789abcdef";
        var sb = new System.Text.StringBuilder(length);
        for (var i = 0; i < length; i++)
        {
            sb.Append(digits[rng.Next(16)]);
        }
        return sb.ToString();
    }

    private static T Pick<T>(IReadOnlyList<T> items, Random rng) => items[rng.Next(items.Count)];

    private static TEnum Weighted<TEnum>(Random rng, params (TEnum value, int weight)[] options)
        where TEnum : struct
    {
        var total = 0;
        foreach (var (_, w) in options)
        {
            checked { total += w; }
        }
        var roll = rng.Next(total);
        foreach (var (value, weight) in options)
        {
            if (roll < weight)
            {
                return value;
            }
            roll -= weight;
        }
        return options[^1].value;
    }

    private static void Shuffle<T>(IList<T> list, Random rng)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
