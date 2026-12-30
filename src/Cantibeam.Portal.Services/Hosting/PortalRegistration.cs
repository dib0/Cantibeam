using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Portal.Services.Sync;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Hosting;

/// <summary>Registers the portal's data and services.</summary>
public static class PortalRegistration
{
    /// <summary>
    /// Adds the database, the business services, the retention job and the data protection keys (kept in the
    /// data directory, so sign-ins survive a restart or a new container). Identity itself is added by the host.
    /// </summary>
    public static IServiceCollection AddPortalServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.Configure<PortalOptions>(configuration.GetSection(PortalOptions.Section));
        services.Configure<DatabaseOptions>(configuration.GetSection(DatabaseOptions.Section));
        services.Configure<SmtpOptions>(configuration.GetSection(SmtpOptions.Section));

        var portal = configuration.GetSection(PortalOptions.Section).Get<PortalOptions>() ?? new PortalOptions();
        var database = configuration.GetSection(DatabaseOptions.Section).Get<DatabaseOptions>() ?? new DatabaseOptions();
        Directory.CreateDirectory(portal.DataPath);
        var provider = PortalDatabase.ParseProvider(database.Provider);
        var connectionString = PortalDatabase.ConnectionString(database, portal);

        services.TryAddSingletonTimeProvider();
        services.AddSingleton(sp =>
        {
            var options = new DbContextOptionsBuilder<PortalDbContext>();
            PortalDatabase.Configure(options, provider, connectionString);
            return options.Options;
        });
        // For ASP.NET Core Identity: accounts are not organisation data, so this context has no organisation.
        services.AddScoped<IOrganisationContext>(_ => new FixedOrganisationContext(null));
        services.AddScoped<PortalDbContext>();

        services.AddSingleton<PortalDb>();
        services.AddSingleton<KeyRing>();
        services.AddSingleton<EncryptedFileStore>();
        services.AddSingleton<OrganisationFiles>();
        services.AddSingleton<IMailSender, MailSender>();
        services.AddSingleton<MailThrottle>();
        services.AddSingleton<JobLeases>();
        services.AddSingleton<AuditLog>();
        services.AddSingleton<IPasswordHasher<PortalUser>, Argon2PasswordHasher>();

        services.AddScoped<OrganisationService>();
        services.AddScoped<MemberService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<SharingService>();
        services.AddScoped<RoleService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<SongNoteService>();
        services.AddScoped<ProposalService>();
        services.AddScoped<NoteService>();
        services.AddScoped<Chat.ChatService>();
        services.AddScoped<Chat.ChatSafety>();
        services.AddScoped<SongLibraryService>();
        services.AddScoped<LibraryService>();
        services.AddScoped<AppLinkService>();
        services.AddScoped<SyncService>();
        services.AddScoped<EmailConfirmationService>();
        services.AddScoped<PasswordResetMail>();
        services.AddSingleton<Administration.AdministratorAccounts>();
        services.AddSingleton<Administration.PortalAdministration>();
        services.AddScoped<Cantibeam.Portal.Services.Assistants.AssistantPlanner>();
        services.AddScoped<Cantibeam.Portal.Services.Mobile.MemberPlanner>();

        services.AddSingleton<RetentionJob>();
        services.AddHostedService(sp => sp.GetRequiredService<RetentionJob>());

        services.AddDataProtection()
            .SetApplicationName("Cantibeam.Portal")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(portal.DataPath, "keys", "dataprotection")));
        return services;
    }

    /// <summary>Applies the migrations; call once at start, before serving requests.</summary>
    public static async Task MigratePortalDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        await using var db = services.GetRequiredService<PortalDb>().Unscoped();
        await PortalDatabase.MigrateAsync(db, cancellationToken).ConfigureAwait(false);
        // Generate (or check) the master key now, rather than at the first upload.
        _ = services.GetRequiredService<KeyRing>();
        _ = services.GetRequiredService<IOptions<PortalOptions>>().Value;
    }

    private static void TryAddSingletonTimeProvider(this IServiceCollection services)
    {
        if (!services.Any(d => d.ServiceType == typeof(TimeProvider)))
        {
            services.AddSingleton(TimeProvider.System);
        }
    }
}
