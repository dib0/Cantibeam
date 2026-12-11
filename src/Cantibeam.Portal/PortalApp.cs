using System.Threading.RateLimiting;
using Cantibeam.Core;
using Cantibeam.Portal.Api;
using Cantibeam.Portal.Components;
using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.ViewModels;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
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
        builder.Services.AddScoped<AuthenticationStateProvider, RevalidatingStateProvider>();
        builder.Services.AddPortalViewModels();
        builder.Services.AddHttpContextAccessor();

        builder.Services.AddRazorComponents().AddInteractiveServerComponents(o =>
        {
            o.DetailedErrors = builder.Environment.IsDevelopment();
        }).AddHubOptions(o => o.MaximumReceiveMessageSize = 64 * 1024);
        builder.Services.AddAntiforgery();

        builder.Services.Configure<KestrelServerOptions>(o => o.Limits.MaxRequestBodySize = (long)portal.MaxUploadMegabytes * 1024 * 1024 + 1024 * 1024);
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            // Behind a reverse proxy or Azure's front end: the original scheme and client address.
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();
        });
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Form posts to the account pages (sign-in, registration, password reset): a brake on password guessing.
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                HttpMethods.IsPost(context.Request.Method) && context.Request.Path.StartsWithSegments("/account", StringComparison.OrdinalIgnoreCase)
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
        builder.Services.AddHealthChecks();

        replaceServices?.Invoke(builder.Services);
        var app = builder.Build();
        await app.Services.MigratePortalDatabaseAsync().ConfigureAwait(false);

        app.UseForwardedHeaders();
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
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapStaticAssets();

        app.MapHealthChecks("/health");
        app.MapAccountEndpoints();
        app.MapOAuthEndpoints();
        app.MapSyncApi();
        app.MapDownloads();
        // The security headers middleware already forbids framing; Blazor need not add a second policy.
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = null);
        return app;
    }
}
