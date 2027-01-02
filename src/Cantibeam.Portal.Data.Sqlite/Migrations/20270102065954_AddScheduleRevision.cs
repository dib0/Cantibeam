using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cantibeam.Portal.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleRevision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "Schedules",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // What the apps remembered of a schedule until now was its version: they keep matching.
            migrationBuilder.Sql("UPDATE \"Schedules\" SET \"Revision\" = \"Version\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Revision",
                table: "Schedules");
        }
    }
}
