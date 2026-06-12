using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBoxCostLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FlavorName",
                table: "RemoteServers",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Region",
                table: "RemoteServers",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BoxCostEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CloudBoxId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    AgentId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    Tier = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    FlavorName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    Region = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    JobClass = table.Column<string>(type: "TEXT", nullable: false),
                    HourlyRate = table.Column<decimal>(type: "TEXT", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ComputedCost = table.Column<decimal>(type: "TEXT", nullable: true),
                    IsCpuOnly = table.Column<bool>(type: "INTEGER", nullable: false),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 400, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BoxCostEntries", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BoxCostEntries_CloudBoxId",
                table: "BoxCostEntries",
                column: "CloudBoxId");

            migrationBuilder.CreateIndex(
                name: "IX_BoxCostEntries_EndedUtc",
                table: "BoxCostEntries",
                column: "EndedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_BoxCostEntries_StartedUtc",
                table: "BoxCostEntries",
                column: "StartedUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BoxCostEntries");

            migrationBuilder.DropColumn(
                name: "FlavorName",
                table: "RemoteServers");

            migrationBuilder.DropColumn(
                name: "Region",
                table: "RemoteServers");
        }
    }
}
