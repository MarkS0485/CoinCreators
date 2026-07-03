using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentAndLedgerUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PaymentIntents_Address",
                table: "PaymentIntents");

            migrationBuilder.CreateIndex(
                name: "UX_PaymentIntents_ActiveAddress",
                table: "PaymentIntents",
                column: "Address",
                unique: true,
                filter: "\"Status\" = 'AwaitingDeposit'");

            migrationBuilder.CreateIndex(
                name: "UX_CreditLedger_ResellerKindOrder",
                table: "CreditLedgerEntries",
                columns: new[] { "ResellerId", "Kind", "RelatedOrderId" },
                unique: true,
                filter: "\"RelatedOrderId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_PaymentIntents_ActiveAddress",
                table: "PaymentIntents");

            migrationBuilder.DropIndex(
                name: "UX_CreditLedger_ResellerKindOrder",
                table: "CreditLedgerEntries");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentIntents_Address",
                table: "PaymentIntents",
                column: "Address");
        }
    }
}
