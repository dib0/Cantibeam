using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Cantibeam.Portal.Data.MySql;

/// <summary>Lets "dotnet ef" build the context for MySql; the connection string is never used to connect.</summary>
[ExcludeFromCodeCoverage]
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<PortalDbContext>
{
    public PortalDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PortalDbContext>();
        options.UseMySQL("Server=localhost;Database=design;User=design;Password=design", o => o.MigrationsAssembly(typeof(DesignTimeFactory).Assembly.GetName().Name));
        return new PortalDbContext(options.Options, new FixedOrganisationContext(null));
    }
}
