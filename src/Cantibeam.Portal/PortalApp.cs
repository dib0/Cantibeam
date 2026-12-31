using Cantibeam.Portal.Mcp;
using System.Threading.RateLimiting;
using Cantibeam.Core;
using Cantibeam.Portal.Api;
using Cantibeam.Portal.Components;
using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Administration;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.ViewModels;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Cantibeam.Portal;

/// <summary>Builds the portal: services, security, pages and the sync API.</summary>
public static class PortalApp
{
    /// <summary>
    /// Builds the application and brings the database up to date. <paramref name="configure"/> lets tests
    /// change settings and the server first; <paramref name="replaceServices"/> runs after all registrations, to
    /// swap services (such as mail) for fakes.
    /// </summary>
    public static async Task<WebApplication> BuildAsync(string[] args, Action<WebApplicationBuilder>? configure = null, Action<IServiceCollection>? replaceServices = null)
    {
        // The application name is fixed, so static assets are found also when a test host starts the portal.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ApplicationName = typeof(PortalApp).Assembly.GetName().Name });
        configure?.Invoke(builder);
        var portal = builder.Configuration.GetSection(PortalOptions.Section).Get<PortalOptions>() ?? new PortalOptions();

        // Core texts (item kinds, report headings) follow the language of each request.
        CoreText.Translate = PortalText.T;

        builder.Services.AddPortalServices(builder.Configuration);
        builder.Services.AddIdentityCore<PortalUser>(PortalIdentity.Apply)
            .AddEntityFrameworkStores<PortalDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders()
            .AddErrorDescriber<TranslatedIdentityErrors>();
        builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));
        builder.Services.AddAuthentication(o =>
            {
                o.DefaultScheme = IdentityConstants.ApplicationScheme;
                o.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            })
            .AddAdminCookie()
            .AddIdentityCookies(cookies =>
            {
                cookies.ApplicationCookie?.Configure(o =>
                {
                    o.LoginPath = "/account/login";
                    o.LogoutPath = "/account/logout";
                    o.AccessDeniedPath = "/";
                    o.Cookie.Name = ".Cantibeam.Portal";
                    o.Cookie.HttpOnly = true;
                    o.Cookie.SameSite = SameSiteMode.Lax;
                    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                    o.ExpireTimeSpan = TimeSpan.FromDays(14);
                    o.SlidingExpiration = true;
                });
            });
        builder.Services.AddAuthorization();
        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddScoped<CurrentUser>();
        builder.Services.AddScoped<OpenReports>();
        builder.Services.AddScoped<AdminContext>();
        builder.Services.AddScoped<AuthenticationStateProvider, RevalidatingStateProvider>();
        builder.Services.AddPortalViewModels();
        builder.Services.AddHttpContextAccessor();

        builder.Services.AddRazorComponents().AddInteractiveServerComponents(o =>
        {
            o.DetailedErrors = builder.Environment.IsDevelopment();
        }).AddHubOptions(o => o.MaximumReceiveMessageSize = 64 * 1024);
        builder.Services.AddAntiforgery();

        builder.Services.Configure<KestrelServerOptions>(o => o.Limits.MaxRequestBodySize = (long)portal.MaxUploadMegabytes * 1024 * 1024 + 1024 * 1024);
        // Behind a reverse proxy or Azure's front end, set ASPNETCORE_FORWARDEDHEADERS_ENABLED=true so the
        // original scheme and client address are used. It is off by default: trusting those headers from anyone
        // would let a client pick its own address and slip past the rate limits.
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Form posts to the account pages (sign-in, registration, password reset) and the administration pages:
            // a brake on password guessing.
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                HttpMethods.IsPost(context.Request.Method)
                && (context.Request.Path.StartsWithSegments("/account", StringComparison.OrdinalIgnoreCase)
                    || context.Request.Path.StartsWithSegments(AdminAccess.Path, StringComparison.OrdinalIgnoreCase))
                    ? RateLimitPartition.GetFixedWindowLimiter("account:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
                    : RateLimitPartition.GetNoLimiter(string.Empty));
            o.AddPolicy(RateLimits.Sensitive, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            o.AddPolicy(RateLimits.Api, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        builder.Services.AddHealthChecks().AddCheck<PortalHealthCheck>("portal");
        // The MCP server for AI assistants. Stateless: every request carries its token and is checked on its own.
        builder.Services.AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "Cantibeam Portal", Version = typeof(PortalApp).Assembly.GetName().Version?.ToString(3) ?? "1.0.0" };
                o.ServerInstructions = PortalMcpTools.Instructions;
            })
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools<PortalMcpTools>();

        replaceServices?.Invoke(builder.Services);
        var app = builder.Build();
        await app.Services.MigratePortalDatabaseAsync().ConfigureAwait(false);
        // The administrator's account follows the settings: made (and mailed its set-up link) or removed here.
        await app.Services.GetRequiredService<AdministratorAccounts>().EnsureAsync().ConfigureAwait(false);

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/error", createScopeForErrors: true);
            app.UseHsts();
        }

        app.UseMiddleware<SecurityHeaders>();
        // A friendly page for a missing page; the API, the token endpoint and downloads switch it off (NoStatusPages).
        app.UseStatusCodePagesWithReExecute("/not-found");
        app.UseRequestLocalization(o =>
        {
            var cultures = PortalText.Languages.Select(l => l.Code).ToArray();
            o.SetDefaultCulture("en").AddSupportedCultures(cultures).AddSupportedUICultures(cultures);
            o.RequestCultureProviders.Insert(0, new UserLanguageProvider());
        });
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseMiddleware<AdminGate>();
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapStaticAssets();

        app.MapHealthChecks("/health");
        app.MapAccountEndpoints();
        app.MapAdminEndpoints();
        app.MapOAuthEndpoints();
        app.MapOAuthMetadata();
        // Only an AI assistant's access token passes; a request without one learns where to sign in.
        app.UseWhen(c => c.Request.Path.StartsWithSegments(McpAuthentication.Path, StringComparison.OrdinalIgnoreCase),
            branch => branch.UseMiddleware<McpAuthentication>());
        app.MapMcp(McpAuthentication.Path).DisableAntiforgery().RequireRateLimiting(RateLimits.Api);
        app.MapSyncApi();
        app.MapMemberApi();
        app.MapChatApi();
        app.MapDownloads();
        app.MapUploads();
        app.MapPublicLinks();
        // The security headers middleware already forbids framing; Blazor need not add a second policy.
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = null);
        return app;
    }
}
