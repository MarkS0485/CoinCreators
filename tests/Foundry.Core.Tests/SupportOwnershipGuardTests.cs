using System.Security.Claims;
using Foundry.Core.Controllers;
using Foundry.Core.Data;
using Foundry.Core.Models.Business;
using Foundry.Core.Models.Support;
using Foundry.Core.Services.Email;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Foundry.Core.Services.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Foundry.Core.Tests;

/// <summary>
/// IDOR / ownership guards on the customer support surface: a signed-in user can only ever read or
/// reply to their OWN ticket (a foreign ticket id is indistinguishable from a missing one  -  NotFound,
/// never another user's data), and the reply action guards an empty body instead of writing a blank
/// message. These are the access-control invariants the hardening pass verified are present.
/// </summary>
public sealed class SupportOwnershipGuardTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;

    public SupportOwnershipGuardTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        services.AddIdentityCore<IdentityUser>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddSingleton<IEmailService, NoOpEmail>();
        services.Configure<BusinessOptions>(_ => { });
        services.Configure<SlackOptions>(_ => { });
        services.Configure<Foundry.Core.Services.Discord.DiscordOptions>(_ => { });
        services.Configure<NotificationOptions>(o => o.Mode = NotificationMode.Firehose);
        services.AddSingleton<NotificationDispatcher>();
        services.AddScoped<TicketService>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private sealed class NoOpEmail : IEmailService
    {
        public Task SendAsync(string to, string subject, string htmlBody, string? plainText = null, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task SendAsync(IEnumerable<string> to, string subject, string htmlBody, string? plainText = null, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    /// <summary>Seed a ticket (with one message) owned by <paramref name="ownerUserId"/>; return its id.</summary>
    private async Task<int> SeedTicketAsync(string ownerUserId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        var ticket = new Ticket
        {
            OwnerUserId = ownerUserId,
            Type = TicketType.General,
            Status = TicketStatus.Open,
            Subject = "Seed",
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync();
        db.TicketMessages.Add(new TicketMessage
        {
            TicketId = ticket.Id,
            AuthorUserId = ownerUserId,
            AuthorIsStaff = false,
            Body = "first",
            CreatedUtc = now,
        });
        await db.SaveChangesAsync();
        return ticket.Id;
    }

    private SupportController NewControllerFor(string userId, IServiceScope scope)
    {
        var controller = new SupportController(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            scope.ServiceProvider.GetRequiredService<TicketService>());

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId)], "test")),
        };
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, new NoOpTempData());
        return controller;
    }

    private sealed class NoOpTempData : ITempDataProvider
    {
        public IDictionary<string, object?> LoadTempData(HttpContext context) => new Dictionary<string, object?>();
        public void SaveTempData(HttpContext context, IDictionary<string, object?> values) { }
    }

    [Fact]
    public async Task Details_returns_NotFound_for_another_users_ticket()
    {
        var ticketId = await SeedTicketAsync("owner-1");

        using var scope = _provider.CreateScope();
        var controller = NewControllerFor("attacker-2", scope);

        var result = await controller.Details(ticketId);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Details_returns_the_view_for_the_owner()
    {
        var ticketId = await SeedTicketAsync("owner-1");

        using var scope = _provider.CreateScope();
        var controller = NewControllerFor("owner-1", scope);

        var result = await controller.Details(ticketId);

        Assert.IsType<ViewResult>(result);
    }

    [Fact]
    public async Task Reply_on_another_users_ticket_is_NotFound_and_writes_nothing()
    {
        var ticketId = await SeedTicketAsync("owner-1");

        using (var scope = _provider.CreateScope())
        {
            var controller = NewControllerFor("attacker-2", scope);
            var result = await controller.Reply(ticketId, "sneaky", CancellationToken.None);
            Assert.IsType<NotFoundResult>(result);
        }

        // No message was appended by the attacker.
        using var verify = _provider.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var count = await db.TicketMessages.CountAsync(m => m.TicketId == ticketId);
        Assert.Equal(1, count); // only the seeded message
    }

    [Fact]
    public async Task Reply_with_empty_body_is_guarded_and_writes_nothing()
    {
        var ticketId = await SeedTicketAsync("owner-1");

        using (var scope = _provider.CreateScope())
        {
            var controller = NewControllerFor("owner-1", scope);
            var result = await controller.Reply(ticketId, "   ", CancellationToken.None);
            // Guarded: redirect back to Details, no exception, no message written.
            var redirect = Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal(nameof(SupportController.Details), redirect.ActionName);
            Assert.NotNull(controller.TempData["Error"]);
        }

        using var verify = _provider.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var count = await db.TicketMessages.CountAsync(m => m.TicketId == ticketId);
        Assert.Equal(1, count);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
