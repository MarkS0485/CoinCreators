using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoinCreatorsWebsite.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBuildJobFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BuildAttempts",
                table: "CoinRequests",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "BuildFinishedUtc",
                table: "CoinRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BuildLog",
                table: "CoinRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BuildStartedUtc",
                table: "CoinRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastBuildError",
                table: "CoinRequests",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BuildAttempts",
                table: "CoinRequests");

            migrationBuilder.DropColumn(
                name: "BuildFinishedUtc",
                table: "CoinRequests");

            migrationBuilder.DropColumn(
                name: "BuildLog",
                table: "CoinRequests");

            migrationBuilder.DropColumn(
                name: "BuildStartedUtc",
                table: "CoinRequests");

            migrationBuilder.DropColumn(
                name: "LastBuildError",
                table: "CoinRequests");
        }
    }
}
