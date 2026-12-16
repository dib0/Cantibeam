using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cantibeam.Portal.Data.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ScheduleRoles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    OrganisationId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ScheduleId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Role = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: true),
                    PersonName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleRoles", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleRoles_OrganisationId_ScheduleId",
                table: "ScheduleRoles",
                columns: new[] { "OrganisationId", "ScheduleId" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleRoles_OrganisationId_UserId",
                table: "ScheduleRoles",
                columns: new[] { "OrganisationId", "UserId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ScheduleRoles");
        }
    }
}
