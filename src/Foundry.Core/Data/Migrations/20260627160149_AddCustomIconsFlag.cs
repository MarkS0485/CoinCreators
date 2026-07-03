using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomIconsFlag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HasCustomIcons",
                table: "CoinRequests",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HasCustomIcons",
                table: "CoinRequests");
        }
    }
}
