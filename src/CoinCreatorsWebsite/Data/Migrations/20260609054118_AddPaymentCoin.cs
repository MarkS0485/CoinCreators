using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoinCreatorsWebsite.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentCoin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Coin",
                table: "PaymentIntents",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Coin",
                table: "Orders",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Coin",
                table: "PaymentIntents");

            migrationBuilder.DropColumn(
                name: "Coin",
                table: "Orders");
        }
    }
}
