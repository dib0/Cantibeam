using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cantibeam.Portal.Data.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddChatReportsAndBlocks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ChatBlocks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    OrganisationId = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    BlockedUserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatBlocks", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ChatReports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    OrganisationId = table.Column<Guid>(type: "char(36)", nullable: false),
                    OrganisationName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    ReporterId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ReporterName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    ReportedUserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ReportedName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    ConversationId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ConversationName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    MessageId = table.Column<Guid>(type: "char(36)", nullable: true),
                    Reason = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    Details = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    Quote = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", precision: 6, nullable: false),
                    HandledAt = table.Column<DateTimeOffset>(type: "datetime(6)", precision: 6, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatReports", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ChatBlocks_OrganisationId_BlockedUserId",
                table: "ChatBlocks",
                columns: new[] { "OrganisationId", "BlockedUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatBlocks_UserId_BlockedUserId",
                table: "ChatBlocks",
                columns: new[] { "UserId", "BlockedUserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatReports_HandledAt_CreatedAt",
                table: "ChatReports",
                columns: new[] { "HandledAt", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChatBlocks");

            migrationBuilder.DropTable(
                name: "ChatReports");
        }
    }
}
