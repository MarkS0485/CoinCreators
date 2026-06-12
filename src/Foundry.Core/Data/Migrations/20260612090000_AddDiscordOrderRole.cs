using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDiscordOrderRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Task 12: per-order ROLE model. Each order gets a Discord role; the order's private channel
            // grants that role access. This column persists the role snowflake so it is created once and
            // reused idempotently (mirrors DiscordChannelId). Nullable — null until provisioned.
            migrationBuilder.AddColumn<string>(
                name: "DiscordRoleId",
                table: "CoinRequests",
                type: "TEXT",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DiscordRoleId",
                table: "CoinRequests");
        }
    }
}
