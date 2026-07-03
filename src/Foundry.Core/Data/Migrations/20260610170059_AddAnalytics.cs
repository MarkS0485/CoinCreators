using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAnalytics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AnalyticsErrors",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Severity = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    Message = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Stack = table.Column<string>(type: "TEXT", nullable: true),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Line = table.Column<int>(type: "INTEGER", nullable: true),
                    Column = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalyticsErrors", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AnalyticsEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Type = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    TargetTag = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    TargetId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    TargetClass = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    TargetText = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    TargetSelector = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    X = table.Column<int>(type: "INTEGER", nullable: true),
                    Y = table.Column<int>(type: "INTEGER", nullable: true),
                    Data = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalyticsEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AnalyticsLogins",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    OccurredUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Event = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    AttemptedEmail = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    IpAddress = table.Column<string>(type: "TEXT", maxLength: 45, nullable: true),
                    UserAgent = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalyticsLogins", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AnalyticsPageViews",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    VisitedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LeftUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    Url = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Referrer = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    ScrollMaxPct = table.Column<int>(type: "INTEGER", nullable: false),
                    ClickCount = table.Column<int>(type: "INTEGER", nullable: false),
                    KeyCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalyticsPageViews", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AnalyticsPerformances",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Metric = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Value = table.Column<double>(type: "REAL", nullable: false),
                    Rating = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalyticsPerformances", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AnalyticsRequests",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                    Method = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    QueryString = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Area = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Controller = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Action = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    StatusCode = table.Column<int>(type: "INTEGER", nullable: false),
                    BytesReceived = table.Column<long>(type: "INTEGER", nullable: false),
                    BytesSent = table.Column<long>(type: "INTEGER", nullable: false),
                    IpAddress = table.Column<string>(type: "TEXT", maxLength: 45, nullable: true),
                    UserAgent = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true),
                    Referrer = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    ContentType = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    TraceId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    ExceptionType = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    ExceptionMessage = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    ExceptionStack = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalyticsRequests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AnalyticsSessions",
                columns: table => new
                {
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    VisitorId = table.Column<Guid>(type: "TEXT", nullable: true),
                    IpAddress = table.Column<string>(type: "TEXT", maxLength: 45, nullable: true),
                    UserAgent = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    BrowserName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    BrowserVersion = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    OsName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    OsVersion = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    DeviceType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    Country = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Timezone = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Language = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    Referrer = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    LandingPath = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    ScreenW = table.Column<int>(type: "INTEGER", nullable: false),
                    ScreenH = table.Column<int>(type: "INTEGER", nullable: false),
                    ViewportW = table.Column<int>(type: "INTEGER", nullable: false),
                    ViewportH = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalRequests = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalPageViews = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalEvents = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalErrors = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalLoginFails = table.Column<int>(type: "INTEGER", nullable: false),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                    IsAuthenticated = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsBot = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalyticsSessions", x => x.SessionId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsErrors_OccurredUtc",
                table: "AnalyticsErrors",
                column: "OccurredUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsErrors_SessionId",
                table: "AnalyticsErrors",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsEvents_OccurredUtc",
                table: "AnalyticsEvents",
                column: "OccurredUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsEvents_SessionId",
                table: "AnalyticsEvents",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsLogins_OccurredUtc",
                table: "AnalyticsLogins",
                column: "OccurredUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsLogins_SessionId",
                table: "AnalyticsLogins",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsPageViews_SessionId",
                table: "AnalyticsPageViews",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsPageViews_VisitedUtc",
                table: "AnalyticsPageViews",
                column: "VisitedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsPerformances_RecordedUtc",
                table: "AnalyticsPerformances",
                column: "RecordedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsPerformances_SessionId",
                table: "AnalyticsPerformances",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsRequests_SessionId",
                table: "AnalyticsRequests",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsRequests_StartedUtc",
                table: "AnalyticsRequests",
                column: "StartedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsSessions_StartedUtc",
                table: "AnalyticsSessions",
                column: "StartedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsSessions_UserId",
                table: "AnalyticsSessions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsSessions_VisitorId",
                table: "AnalyticsSessions",
                column: "VisitorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AnalyticsErrors");

            migrationBuilder.DropTable(
                name: "AnalyticsEvents");

            migrationBuilder.DropTable(
                name: "AnalyticsLogins");

            migrationBuilder.DropTable(
                name: "AnalyticsPageViews");

            migrationBuilder.DropTable(
                name: "AnalyticsPerformances");

            migrationBuilder.DropTable(
                name: "AnalyticsRequests");

            migrationBuilder.DropTable(
                name: "AnalyticsSessions");
        }
    }
}
