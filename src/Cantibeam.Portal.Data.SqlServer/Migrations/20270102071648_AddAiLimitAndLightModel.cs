using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cantibeam.Portal.Data.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddAiLimitAndLightModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AiDailyLimit",
                table: "Organisations",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "AiLightModel",
                table: "Organisations",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "AiUsed",
                table: "Organisations",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateOnly>(
                name: "AiUsedOn",
                table: "Organisations",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiDailyLimit",
                table: "Organisations");

            migrationBuilder.DropColumn(
                name: "AiLightModel",
                table: "Organisations");

            migrationBuilder.DropColumn(
                name: "AiUsed",
                table: "Organisations");

            migrationBuilder.DropColumn(
                name: "AiUsedOn",
                table: "Organisations");
        }
    }
}
