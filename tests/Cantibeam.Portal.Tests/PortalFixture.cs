using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Library;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Planning;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Cantibeam.Portal.Tests;

/// <summary>Collects mail instead of sending it.</summary>
public sealed class FakeMail : IMailSender
{
    public List<MailMessage> Sent { get; } = [];

    /// <summary>When set, sending throws this, like a mail server that cannot be reached.</summary>
    public Exception? Failure { get; set; }

    public Task SendAsync(MailMessage message, CancellationToken cancellationToken = default)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Sent.Add(message);
        return Task.CompletedTask;
    }

    /// <summary>The token at the end of the last mailed link.</summary>
    public string LastToken() => Sent[^1].Link!.ToString().Split('/')[^1];
}

/// <summary>
/// A whole portal back end on a fresh SQLite database in a temporary data directory, with a fake clock and
/// mail. One per test.
/// </summary>
public sealed class PortalFixture : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly AsyncServiceScope _scope;

    private PortalFixture(string dataDirectory, ServiceProvider services)
    {
        DataDirectory = dataDirectory;
        _services = services;
        _scope = services.CreateAsyncScope();
    }

    public string DataDirectory { get; }

    public FakeTimeProvider Clock => (FakeTimeProvider)_services.GetRequiredService<TimeProvider>();

    public FakeMail Mail => (FakeMail)_services.GetRequiredService<IMailSender>();

    public IServiceProvider Services => _scope.ServiceProvider;

    public T Get<T>()
        where T : notnull => Services.GetRequiredService<T>();

    public OrganisationService Organisations => Get<OrganisationService>();

    public MemberService Members => Get<MemberService>();

    public ScheduleService Schedules => Get<ScheduleService>();

    public NoteService Notes => Get<NoteService>();

    public SharingService Sharing => Get<SharingService>();

    public RoleService Roles => Get<RoleService>();

    public AvailabilityService Availability => Get<AvailabilityService>();

    public SongNoteService SongNotes => Get<SongNoteService>();

    public ProposalService Proposals => Get<ProposalService>();

    public SongLibraryService Songs => Get<SongLibraryService>();

    public LibraryService Library => Get<LibraryService>();

    public AppLinkService Links => Get<AppLinkService>();

    public SyncService Sync => Get<SyncService>();

    public PortalDb Portal => Get<PortalDb>();

    public static async Task<PortalFixture> CreateAsync(Action<Dictionary<string, string?>>? configure = null)
    {
        var data = Directory.CreateTempSubdirectory("cantibeam-portal-").FullName;
        var settings = new Dictionary<string, string?>
        {
            ["Portal:DataDirectory"] = data,
            ["Portal:RegistrationEnabled"] = "true",
            ["Portal:MaxUploadMegabytes"] = "1",
        };
        configure?.Invoke(settings);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging(l => l.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero)));
        services.AddPortalServices(configuration);
        services.AddSingleton<IMailSender, FakeMail>();
        // Cheap Argon2 settings: the hasher's own tests use the real ones.
        services.AddSingleton<IPasswordHasher<PortalUser>>(new Argon2PasswordHasher(new Argon2Parameters(64, 1, 1)));
        services.AddIdentityCore<PortalUser>(PortalIdentity.Apply)
            .AddEntityFrameworkStores<PortalDbContext>()
            .AddDefaultTokenProviders();
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await provider.MigratePortalDatabaseAsync(TestContext.Current.CancellationToken);
        return new PortalFixture(data, provider);
    }

    public EmailConfirmationService Confirmation => Get<EmailConfirmationService>();

    /// <summary>Registers an organisation and returns its owner, with the e-mail address confirmed unless asked not to.</summary>
    public async Task<PortalUser> RegisterAsync(string email = "owner@example.org", string organisation = "St. Example", string language = "en", bool confirm = true)
    {
        var (user, errors) = await Organisations.RegisterAsync(email, "Olivia Owner", "correct horse battery", organisation, language, TestContext.Current.CancellationToken);
        Assert.Empty(errors);
        if (confirm)
        {
            await Confirmation.MarkConfirmedAsync(user!);
        }

        return user!;
    }

    /// <summary>Invites and accepts a member of the owner's organisation.</summary>
    public async Task<PortalUser> AddMemberAsync(PortalUser owner, string email = "member@example.org", string name = "Mark Member")
    {
        var ct = TestContext.Current.CancellationToken;
        await Members.InviteAsync(owner.Id, email, token => new Uri("https://portal.test/invite/" + token), ct);
        var (user, errors) = await Members.AcceptInvitationAsync(Mail.LastToken(), name, "another good password", ct);
        Assert.Empty(errors);
        return user!;
    }

    /// <summary>Links an app for a user through the whole OAuth flow and returns the app's principal and tokens.</summary>
    public async Task<(AppPrincipal App, Cantibeam.Sync.Contracts.TokenResponseDto Tokens)> LinkAppAsync(PortalUser user, string device = "Church PC")
    {
        var ct = TestContext.Current.CancellationToken;
        var verifier = new string('v', 50);
        var code = await Links.CreateCodeAsync(user.Id, device, "http://127.0.0.1:5000/callback", Secrets.PkceChallenge(verifier), ct);
        var tokens = await Links.ExchangeCodeAsync(code, verifier, "http://127.0.0.1:5000/callback", Cantibeam.Sync.Contracts.SyncApi.DesktopClientId, ct);
        var app = await Links.AuthenticateAsync(tokens.AccessToken, ct);
        return (app!, tokens);
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A file still open on Windows; the temp folder is cleaned up eventually.
        }
    }
}
