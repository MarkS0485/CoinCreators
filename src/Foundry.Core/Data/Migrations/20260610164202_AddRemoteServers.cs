using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRemoteServers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AssignedServerId",
                table: "CoinRequests",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AssignmentKind",
                table: "CoinRequests",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RemoteServers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    AgentId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    Endpoint = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Cores = table.Column<int>(type: "INTEGER", nullable: false),
                    RamGb = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    LastHeartbeatUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    AllowedVerbsCsv = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    AllowedBasesCsv = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    InFlight = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemoteServers", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RemoteServers_AgentId",
                table: "RemoteServers",
                column: "AgentId");

            migrationBuilder.CreateIndex(
                name: "IX_RemoteServers_Name",
                table: "RemoteServers",
                column: "Name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RemoteServers");

            migrationBuilder.DropColumn(
                name: "AssignedServerId",
                table: "CoinRequests");

            migrationBuilder.DropColumn(
                name: "AssignmentKind",
                table: "CoinRequests");
        }
    }
}
