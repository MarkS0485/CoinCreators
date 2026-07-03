using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBackfillScheduling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DueUtc",
                table: "BackfillTasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EarliestStartUtc",
                table: "BackfillTasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OccurrenceKey",
                table: "BackfillTasks",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_BackfillTasks_OccurrenceKey",
                table: "BackfillTasks",
                column: "OccurrenceKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BackfillTasks_OccurrenceKey",
                table: "BackfillTasks");

            migrationBuilder.DropColumn(
                name: "DueUtc",
                table: "BackfillTasks");

            migrationBuilder.DropColumn(
                name: "EarliestStartUtc",
                table: "BackfillTasks");

            migrationBuilder.DropColumn(
                name: "OccurrenceKey",
                table: "BackfillTasks");
        }
    }
}
