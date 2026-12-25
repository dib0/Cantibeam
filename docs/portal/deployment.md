# Running the Cantibeam Portal

The portal is one ASP.NET Core application. It needs a data directory (database, encrypted files, keys) and,
for e-mail, an SMTP account. It runs on its own, in Docker or on Azure.

## Settings

Settings live in `appsettings.json` next to the application and can be overridden by environment variables
(`__` separates sections).

| Setting | Environment variable | Default |
| --- | --- | --- |
| `Portal:DataDirectory` | `Portal__DataDirectory` | `data` (`/data` in Docker) |
| `Portal:PublicUrl` | `Portal__PublicUrl` | taken from the request |
| `Portal:RegistrationEnabled` | `Portal__RegistrationEnabled` | `true` |
| `Portal:MasterKey` | `Portal__MasterKey` | generated into `<data>/keys/master.key` |
| `Portal:MaxUploadMegabytes` | `Portal__MaxUploadMegabytes` | `1024` |
| `Portal:MaxChatFileMegabytes` | `Portal__MaxChatFileMegabytes` | `25` (the largest file members share in a chat) |
| `Portal:ChatFileDays` | `Portal__ChatFileDays` | `90` (days a file shared in a chat is kept; `0` keeps them) |
| `Portal:Operator` | `Portal__Operator` | empty (who runs the portal, named in the privacy statement) |
| `Portal:PrivacyContact` | `Portal__PrivacyContact` | empty (e-mail address for privacy requests) |
| `Portal:AdminEmail` | `Portal__AdminEmail` | empty: no administration pages (the address of the one administrator of `/admin`) |
| `Portal:AdminHost` | `Portal__AdminHost` | empty: `/admin` answers on every host name (else only on this one) |
| `Database:Provider` | `Database__Provider` | `Sqlite` (or `MySql`, `SqlServer`) |
| `Database:ConnectionString` | `Database__ConnectionString` | `Data Source=<data>/portal.db` |
| `Smtp:Host` | `Smtp__Host` | empty: mail is written to `<data>/mail` as `.eml` files |
| `Smtp:Port` | `Smtp__Port` | `587` |
| `Smtp:UserName`, `Smtp:Password` | `Smtp__UserName`, `Smtp__Password` | empty |
| `Smtp:From` | `Smtp__From` | `Cantibeam Portal <portal@localhost>` |
| `Smtp:Security` | `Smtp__Security` | `StartTls` (or `SslOnConnect`, `None`) |

- Set `Portal:PublicUrl` (for example `https://portal.cantibeam.com`) when the portal runs behind a proxy, so
  links in e-mails point to the right address.
- Behind a reverse proxy or Azure's front end, also set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, so the
  portal sees the visitor's address and HTTPS. Do not set it when the portal is reachable directly: anyone could
  then pretend to come from another address.
- The database is created and migrated when the portal starts.

## Keys and backups

The data directory holds everything: the SQLite database, `organisations/<id>/files` (every file encrypted with
its organisation's key), `keys/master.key` (which protects those keys) and `keys/dataprotection` (sign-in
cookies). Back up the whole directory. Whoever has the directory and the master key can read the files: for
more separation, put the master key in a secret store and pass it as `Portal__MasterKey` (32 bytes, base64,
for example from `openssl rand -base64 32`). Losing the master key makes the stored files unreadable.

## Docker

```sh
docker run -d --name cantibeam-portal -p 8080:8080 \
  -v /srv/cantibeam-portal:/data \
  -e Portal__PublicUrl=https://portal.example.org \
  -e Smtp__Host=smtp.example.org -e Smtp__UserName=portal -e Smtp__Password=... \
  -e Smtp__From="Cantibeam Portal <portal@example.org>" \
  ghcr.io/dib0/cantibeam-portal:latest
```

The image listens on port 8080 (plain HTTP): put a reverse proxy with HTTPS in front of it. It runs as a
non-root user; the mapped directory must be writable for user id 1654.

Images: `:latest` and `:<version>` come from releases; `:test` follows the `Development` branch (it runs
portal-test.cantibeam.com). Build one yourself from the repository root:

```sh
docker build -f src/Cantibeam.Portal/Dockerfile -t cantibeam-portal .
```

### MySQL or SQL Server

```sh
-e Database__Provider=MySql -e Database__ConnectionString="Server=db;Database=cantibeam;User=cantibeam;Password=..."
-e Database__Provider=SqlServer -e Database__ConnectionString="Server=db;Database=cantibeam;User Id=cantibeam;Password=...;TrustServerCertificate=True"
```

The files stay in the data directory, so map it also with a database server.

### Moving between databases

`copy-database` copies everything in the configured database to another, empty one (any of the three providers,
in either direction) instead of starting the web site. Stop the portal first.

```sh
docker run --rm -v ./data:/data -e Database__Provider=Sqlite cantibeam-portal \
  copy-database --to MySql --to-connection "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

- `--to`, `--to-connection`: the target. `--to Sqlite` without a connection string is `portal.db` in the data
  directory.
- `--from`, `--from-connection`: a source other than the configured one.
- The target gets its tables (migrations) first and is refused when it holds rows. The copy is one transaction
  and is checked by row counts before it is committed, so a failure leaves the target empty. The source is not
  changed.
- Exit code 0 when copied, 1 when refused or failed (one line says why), 2 for a command line it does not
  understand.
- The files and keys are not in the database: keep the same data directory and master key.

## Azure

On Azure App Service (Linux, container): use the image above, set the settings as application settings, add
`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` and `WEBSITES_PORT=8080`, and mount an Azure Files share at `/data`.
With several instances, use Azure SQL (`SqlServer`) instead of SQLite, and keep the master key in Key Vault.
The health check path is `/health`.

## On its own

Install the ASP.NET Core 10 runtime, then:

```sh
dotnet publish src/Cantibeam.Portal -c Release -o /opt/cantibeam-portal
cd /opt/cantibeam-portal && ASPNETCORE_URLS=http://127.0.0.1:8080 dotnet Cantibeam.Portal.dll
```

Run it as a service (systemd, or a Windows service) behind a web server that handles HTTPS.

## Registration

With `Portal:RegistrationEnabled` set to `false`, nobody can sign up: owners of existing organisations still
invite people. To start a closed portal, register the first organisation with registration on, then turn it off.

A new owner confirms the e-mail address through a mailed link before the first sign-in, so the portal needs
working SMTP settings (without them the mail lands in `<data>/mail`). Registrations not confirmed within 7 days
are removed with their organisation, which frees the address again. Invited people need no confirmation: the
invitation reached them at that address, and a password reset through a mailed link confirms an address too.
Accounts that existed before confirmation was introduced were marked confirmed by a migration.
