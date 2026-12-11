using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Cantibeam.Portal.Data.SqlServer;

/// <summary>Lets "dotnet ef" build the context for SqlServer; the connection string is never used to connect.</summary>
[ExcludeFromCodeCoverage]
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<PortalDbContext>
{
    public PortalDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PortalDbContext>();
        options.UseSqlServer("Server=localhost;Database=design;Trusted_Connection=True", o => o.MigrationsAssembly(typeof(DesignTimeFactory).Assembly.GetName().Name));
        return new PortalDbContext(options.Options, new FixedOrganisationContext(null));
    }
}
