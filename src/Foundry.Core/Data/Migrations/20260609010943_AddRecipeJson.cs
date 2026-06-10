using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRecipeJson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RecipeJson",
                table: "CoinRequests",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RecipeJson",
                table: "CoinRequests");
        }
    }
}
