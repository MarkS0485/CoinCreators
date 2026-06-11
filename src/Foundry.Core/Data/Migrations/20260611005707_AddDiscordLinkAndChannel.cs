using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDiscordLinkAndChannel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DiscordChannelCreatedUtc",
                table: "CoinRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DiscordChannelId",
                table: "CoinRequests",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DiscordUserLinks",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    DiscordUserId = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    DiscordUsername = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    LinkedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    GuildMember = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscordUserLinks", x => x.UserId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DiscordUserLinks_DiscordUserId",
                table: "DiscordUserLinks",
                column: "DiscordUserId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DiscordUserLinks");

            migrationBuilder.DropColumn(
                name: "DiscordChannelCreatedUtc",
                table: "CoinRequests");

            migrationBuilder.DropColumn(
                name: "DiscordChannelId",
                table: "CoinRequests");
        }
    }
}
