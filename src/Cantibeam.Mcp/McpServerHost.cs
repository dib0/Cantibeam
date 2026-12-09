using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace Cantibeam.Mcp;

/// <summary>
/// Serves the Cantibeam tools to AI assistants (Claude Code, Codex, ...) over MCP's streamable HTTP
/// transport. It listens on this computer only and every request needs the token as a bearer token.
/// </summary>
public sealed class McpServerHost : IAsyncDisposable
{
    public const int DefaultPort = 1112;
    public const string Path = "/mcp";
    public const string ServerName = "cantibeam";

    private WebApplication? _app;
    private string? _token;

    public bool IsRunning => _app is not null;

    public int Port { get; private set; }

    public static string Endpoint(int port) => string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}{Path}");

    /// <summary>
    /// Starts the server, or restarts it when the port or token changed (an assistant that is connected
    /// keeps working when nothing changed); throws <see cref="IOException"/> when the port is in use.
    /// </summary>
    public async Task StartAsync(int port, string token, CantibeamLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (string.IsNullOrWhiteSpace(token) || token.Trim().Length < BearerToken.MinimumLength)
        {
            throw new ArgumentException($"The token must be at least {BearerToken.MinimumLength} characters.", nameof(token));
        }

        if (IsRunning && Port == port && string.Equals(_token, token.Trim(), StringComparison.Ordinal))
        {
            return;
        }

        await StopAsync();
        var version = typeof(McpServerHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 4 * 1024 * 1024;
            // This computer only: phones and other computers on the network cannot reach it.
            kestrel.Listen(IPAddress.Loopback, port);
            if (System.Net.Sockets.Socket.OSSupportsIPv6)
            {
                kestrel.Listen(IPAddress.IPv6Loopback, port);
            }
        });
        builder.Services.AddSingleton(library);
        builder.Services.AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = ServerName, Title = "Cantibeam", Version = version };
                o.ServerInstructions = CantibeamTools.Instructions;
            })
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools<CantibeamTools>();

        var app = builder.Build();
        var bearer = new BearerToken(token.Trim());
        app.Use(async (context, next) =>
        {
            if (!bearer.Accepts(context.Request.Headers.Authorization))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return;
            }

            await next(context);
        });
        app.MapMcp(Path);

        try
        {
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        _app = app;
        _token = token.Trim();
        Port = port;
    }

    public async Task StopAsync()
    {
        if (_app is { } app)
        {
            _app = null;
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    /// <summary>The command that adds this server to Claude Code, for pasting into a terminal.</summary>
    public static string ClaudeCodeCommand(int port, string token) =>
        $"claude mcp add --scope user --transport http {ServerName} {Endpoint(port)} --header \"Authorization: Bearer {token}\"";

    /// <summary>The lines to add to Codex's config.toml (in the .codex folder in the user's home folder).</summary>
    public static string CodexConfig(int port, string token) =>
        $"""
         [mcp_servers.{ServerName}]
         url = "{Endpoint(port)}"
         http_headers = {"{"} "Authorization" = "Bearer {token}" {"}"}
         """;

    /// <summary>
    /// An opencode.json for OpenCode (in .config/opencode in the user's home folder). OAuth is switched
    /// off, because OpenCode tries OAuth for remote servers unless told the header is the credential.
    /// </summary>
    public static string OpenCodeConfig(int port, string token)
    {
        var config = new System.Text.Json.Nodes.JsonObject
        {
            ["$schema"] = "https://opencode.ai/config.json",
            ["mcp"] = new System.Text.Json.Nodes.JsonObject
            {
                ["servers"] = new System.Text.Json.Nodes.JsonObject
                {
                    [ServerName] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "remote",
                        ["url"] = Endpoint(port),
                        ["oauth"] = false,
                        ["headers"] = new System.Text.Json.Nodes.JsonObject { ["Authorization"] = $"Bearer {token}" },
                    },
                },
            },
        };
        return config.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>Checks "Authorization: Bearer ..." in constant time.</summary>
public sealed class BearerToken(string token)
{
    public const int MinimumLength = 16;

    private readonly byte[] _hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));

    public bool Accepts(string? authorization)
    {
        const string Scheme = "Bearer ";
        if (authorization is null || !authorization.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var offered = SHA256.HashData(Encoding.UTF8.GetBytes(authorization[Scheme.Length..].Trim()));
        return CryptographicOperations.FixedTimeEquals(offered, _hash);
    }

    /// <summary>A random token of 43 URL-safe characters (256 bits).</summary>
    public static string Generate() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}
