using Cantibeam.Portal.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cantibeam.Portal.Data.SqlServer.Migrations
{
    /// <summary>
    /// E-mail confirmation became required for signing in. Accounts made before that could already sign in: they
    /// are marked confirmed, so nobody is locked out by the update. The model itself does not change.
    /// </summary>
    [DbContext(typeof(PortalDbContext))]
    [Migration("20261211120000_ConfirmExistingEmails")]
    public partial class ConfirmExistingEmails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE AspNetUsers SET EmailConfirmed = 1 WHERE EmailConfirmed = 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: which accounts were unconfirmed before is not known any more.
        }
    }
}
