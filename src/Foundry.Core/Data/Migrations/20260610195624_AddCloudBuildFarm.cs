using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCloudBuildFarm : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CloudBoxId",
                table: "RemoteServers",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CloudProvisionedUtc",
                table: "RemoteServers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Tier",
                table: "RemoteServers",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CloudAgentSecrets",
                columns: table => new
                {
                    AgentId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    ProtectedSecret = table.Column<string>(type: "TEXT", nullable: false),
                    AllowedVerbsCsv = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    AllowedBasesCsv = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    CloudBoxId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudAgentSecrets", x => x.AgentId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CloudAgentSecrets_CloudBoxId",
                table: "CloudAgentSecrets",
                column: "CloudBoxId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CloudAgentSecrets");

            migrationBuilder.DropColumn(
                name: "CloudBoxId",
                table: "RemoteServers");

            migrationBuilder.DropColumn(
                name: "CloudProvisionedUtc",
                table: "RemoteServers");

            migrationBuilder.DropColumn(
                name: "Tier",
                table: "RemoteServers");
        }
    }
}
