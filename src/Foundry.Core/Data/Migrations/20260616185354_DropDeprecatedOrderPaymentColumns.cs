using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class DropDeprecatedOrderPaymentColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BalanceGbp",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "BalancePaid",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "DepositGbp",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "DepositIntentId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "DepositPaid",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "ExpectedDeliveryUtc",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "IsPreOrder",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "LinkedCoinOrderId",
                table: "Orders");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "BalanceGbp",
                table: "Orders",
                type: "TEXT",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "BalancePaid",
                table: "Orders",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "DepositGbp",
                table: "Orders",
                type: "TEXT",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "DepositIntentId",
                table: "Orders",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DepositPaid",
                table: "Orders",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpectedDeliveryUtc",
                table: "Orders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsPreOrder",
                table: "Orders",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "LinkedCoinOrderId",
                table: "Orders",
                type: "INTEGER",
                nullable: true);
        }
    }
}
