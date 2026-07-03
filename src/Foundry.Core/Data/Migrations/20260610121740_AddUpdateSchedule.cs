using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUpdateSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastUpdateBaseRef",
                table: "Orders",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastUpdateStatus",
                table: "Orders",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastUpdateUtc",
                table: "Orders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextUpdateDueUtc",
                table: "Orders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdateClaimedUtc",
                table: "Orders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Orders_Status_MaintenancePlan_NextUpdateDueUtc",
                table: "Orders",
                columns: new[] { "Status", "MaintenancePlan", "NextUpdateDueUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Orders_Status_MaintenancePlan_NextUpdateDueUtc",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "LastUpdateBaseRef",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "LastUpdateStatus",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "LastUpdateUtc",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "NextUpdateDueUtc",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "UpdateClaimedUtc",
                table: "Orders");
        }
    }
}
