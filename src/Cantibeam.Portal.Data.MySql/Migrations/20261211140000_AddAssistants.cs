using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cantibeam.Portal.Data.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddAssistants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "McpEnabled",
                table: "Organisations",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ClientId",
                table: "AuthorisationCodes",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ClientId",
                table: "AppLinks",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            // Links made before assistants existed are all desktop apps.
            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "AppLinks",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Desktop");

            migrationBuilder.CreateTable(
                name: "OAuthClients",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    ClientId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    RedirectUris = table.Column<string>(type: "varchar(2100)", maxLength: 2100, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", precision: 6, nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "datetime(6)", precision: 6, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OAuthClients", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_OAuthClients_ClientId",
                table: "OAuthClients",
                column: "ClientId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OAuthClients");

            migrationBuilder.DropColumn(
                name: "McpEnabled",
                table: "Organisations");

            migrationBuilder.DropColumn(
                name: "ClientId",
                table: "AuthorisationCodes");

            migrationBuilder.DropColumn(
                name: "ClientId",
                table: "AppLinks");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "AppLinks");
        }
    }
}
