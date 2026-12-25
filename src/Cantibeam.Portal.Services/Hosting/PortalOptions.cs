namespace Cantibeam.Portal.Services.Hosting;

/// <summary>The "Portal" section of the settings (environment variables <c>Portal__*</c>).</summary>
public sealed class PortalOptions
{
    public const string Section = "Portal";

    /// <summary>Where the database (SQLite), the encrypted files, the keys and unsent mail are kept.</summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>The address people use to reach the portal, for links in e-mails; empty takes it from the request.</summary>
    public string PublicUrl { get; set; } = string.Empty;

    /// <summary>True when anyone may create an account and an organisation; otherwise only invited people join.</summary>
    public bool RegistrationEnabled { get; set; } = true;

    /// <summary>
    /// The master key (32 bytes, base64) that protects the organisations' file keys. Empty: a key is generated
    /// once into <c>&lt;data&gt;/keys/master.key</c>. Set it (from a secret store) to keep it apart from the data.
    /// </summary>
    public string MasterKey { get; set; } = string.Empty;

    /// <summary>
    /// The most new registrations the portal accepts in an hour, over all visitors together. It keeps an open
    /// portal from being used to send confirmation mails to many addresses.
    /// </summary>
    public int MaxRegistrationsPerHour { get; set; } = 20;

    /// <summary>The largest file that can be uploaded, in megabytes.</summary>
    public int MaxUploadMegabytes { get; set; } = 1024;

    /// <summary>The largest file that can be shared in a chat, in megabytes. Devices encrypt a file in memory, so keep it modest.</summary>
    public int MaxChatFileMegabytes { get; set; } = 25;

    /// <summary>How many days a file shared in a chat is kept; its message stays. 0 keeps files as long as their chat.</summary>
    public int ChatFileDays { get; set; } = 90;

    /// <summary>
    /// True to let owners use an AI server on a private network (such as Ollama on the church's own network). Off by
    /// default: on a portal open to registration, it would let anyone make the portal connect into its own network.
    /// </summary>
    public bool AllowPrivateAiAddresses { get; set; }

    /// <summary>Who runs this portal (a person, church or company), named in the privacy statement. Empty: not named.</summary>
    public string Operator { get; set; } = string.Empty;

    /// <summary>The e-mail address for privacy questions and requests, shown in the privacy statement. Empty: none shown.</summary>
    public string PrivacyContact { get; set; } = string.Empty;

    /// <summary>
    /// The e-mail address of the person who runs the portal. With it, the administration pages under
    /// <c>/admin</c> exist and this address is their only account; the portal mails it a link to choose a password
    /// and set up an authenticator app. Empty (the default): there are no administration pages.
    /// </summary>
    public string AdminEmail { get; set; } = string.Empty;

    /// <summary>
    /// The host name the administration pages answer on, such as <c>admin.portal.example.org</c>, so a firewall
    /// rule can guard them. Empty: they answer on every host name of the portal.
    /// </summary>
    public string AdminHost { get; set; } = string.Empty;

    /// <summary>
    /// The portal's address for links in e-mails and instructions: <see cref="PublicUrl"/> when it is a valid
    /// http(s) address, else <paramref name="requestBase"/> (the address the current request came in on).
    /// </summary>
    public Uri PublicBase(Uri requestBase)
    {
        ArgumentNullException.ThrowIfNull(requestBase);
        if (Uri.TryCreate(PublicUrl.Trim(), UriKind.Absolute, out var configured) && configured.Scheme is "http" or "https")
        {
            return configured.AbsoluteUri.EndsWith('/') ? configured : new Uri(configured.AbsoluteUri + "/");
        }

        return requestBase;
    }

    /// <summary>The full path of <see cref="DataDirectory"/>.</summary>
    public string DataPath => Path.GetFullPath(DataDirectory);
}

/// <summary>The "Database" section.</summary>
public sealed class DatabaseOptions
{
    public const string Section = "Database";

    /// <summary>Sqlite (default), MySql or SqlServer.</summary>
    public string Provider { get; set; } = "Sqlite";

    /// <summary>The connection string; empty for SQLite uses <c>&lt;data&gt;/portal.db</c>.</summary>
    public string ConnectionString { get; set; } = string.Empty;
}

/// <summary>The "Smtp" section. Without a host, mail is written to <c>&lt;data&gt;/mail</c> as .eml files.</summary>
public sealed class SmtpOptions
{
    public const string Section = "Smtp";

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 587;

    public string UserName { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    /// <summary>The sender address, such as <c>Cantibeam Portal &lt;portal@example.org&gt;</c>.</summary>
    public string From { get; set; } = "Cantibeam Portal <portal@localhost>";

    /// <summary>
    /// "StartTls" (default, port 587), "SslOnConnect" (port 465) or "None" (only for a relay on the same host).
    /// </summary>
    public string Security { get; set; } = "StartTls";
}
