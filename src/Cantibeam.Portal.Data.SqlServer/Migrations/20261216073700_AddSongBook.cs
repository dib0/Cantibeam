using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cantibeam.Portal.Data.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddSongBook : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SongBook",
                table: "Songs",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SongNumber",
                table: "Songs",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SongBook",
                table: "Songs");

            migrationBuilder.DropColumn(
                name: "SongNumber",
                table: "Songs");
        }
    }
}
