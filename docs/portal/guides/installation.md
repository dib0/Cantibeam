# Installing the Cantibeam Portal

*Languages: English · [Nederlands](installation.nl.md) · [Deutsch](installation.de.md) · [Français](installation.fr.md) · [Español](installation.es.md)*

This guide is for the person who installs and looks after a Cantibeam Portal: a volunteer with some experience
with servers, or the IT person of a church. It explains how to put the portal online, how to set it up and how to
keep it running. Using the portal is explained in the [user guide](user-guide.md).

## 1. What you need

- **A server** that is reachable from the internet: a small Linux virtual server (1 CPU, 1 GB of memory and a few
  GB of disk space is enough for a church), Azure App Service, or any computer that can run Docker.
- **A domain name** for the portal, such as `portal.yourchurch.org`, pointing to that server.
- **An e-mail account for sending** (SMTP): the portal sends invitations, confirmation links and password reset
  links. An account such as `noreply@yourchurch.org` at your e-mail provider works.
- **Docker** (recommended), or the ASP.NET Core 10 runtime.

The portal stores everything in one **data folder**: the database, the encrypted files and the keys. Plan where
that folder lives and how it is backed up.

## 2. Quick start with Docker and automatic HTTPS

This setup uses two containers: the portal, and [Caddy](https://caddyserver.com), a web server that gets and
renews an HTTPS certificate on its own.

1. Make a folder for the portal on the server and go into it:

   ```sh
   mkdir -p /srv/cantibeam-portal/data && cd /srv/cantibeam-portal
   ```

2. Let the portal (which runs as user id 1654, not as root) write to the data folder:

   ```sh
   sudo chown 1654 data
   ```

3. Create a file `Caddyfile` with your domain name:

   ```
   portal.yourchurch.org {
       reverse_proxy portal:8080
   }
   ```

4. Create a file `compose.yaml`, and fill in your own domain name and e-mail settings:

   ```yaml
   services:
     portal:
       image: ghcr.io/dib0/cantibeam-portal:latest
       restart: unless-stopped
       volumes:
         - ./data:/data
       environment:
         Portal__PublicUrl: https://portal.yourchurch.org
         Portal__Operator: Your Church
         Portal__PrivacyContact: privacy@yourchurch.org
         ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"
         Smtp__Host: smtp.yourprovider.com
         Smtp__Port: "587"
         Smtp__UserName: noreply@yourchurch.org
         Smtp__Password: "your-mail-password"
         Smtp__From: "Your Church Portal <noreply@yourchurch.org>"
     caddy:
       image: caddy:2
       restart: unless-stopped
       ports:
         - "80:80"
         - "443:443"
       volumes:
         - ./Caddyfile:/etc/caddy/Caddyfile
         - caddy-data:/data
   volumes:
     caddy-data:
   ```

5. Start both containers:

   ```sh
   docker compose up -d
   ```

6. Open `https://portal.yourchurch.org`. The first start creates the database; this takes a few seconds.

The portal itself is not published on a port of the server: only Caddy is. Keep it that way, because the portal
trusts the forwarded headers it gets from Caddy (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`). If the portal were
reachable directly, anyone could pretend to come from another address.

## 3. Settings

All settings can be given as environment variables, as in the example above. Two underscores separate a
section from a setting: `Smtp__Host` is the setting `Host` in the section `Smtp`.

| Environment variable | What it does | Default |
| --- | --- | --- |
| `Portal__PublicUrl` | The address people use, for links in e-mails | taken from the request |
| `Portal__RegistrationEnabled` | `true`: anyone can register a church. `false`: only invited people can join | `true` |
| `Portal__MaxRegistrationsPerHour` | The most new registrations in an hour, over all visitors together, so an open portal cannot be used to send many mails. Each address also gets at most 3 account e-mails a day | `20` |
| `Portal__Operator` | Who runs this portal, named in the privacy statement | empty |
| `Portal__PrivacyContact` | E-mail address for questions about privacy, shown in the privacy statement | empty |
| `Portal__AdminEmail` | Your own e-mail address, to get the administration pages at `/admin` (see section 5) | empty: no administration pages |
| `Portal__AdminHost` | A host name of its own for the administration pages, such as `admin.portal.yourchurch.org` | empty: every host name of the portal |
| `Portal__AllowPrivateAiAddresses` | `true` lets owners use an AI server on a private network, such as Ollama next to the portal. Leave it off on a portal open to registration | `false` |
| `Portal__MasterKey` | The key that protects the encrypted files (see section 6) | generated in the data folder |
| `Portal__MaxUploadMegabytes` | The largest file that can be uploaded | `1024` |
| `Portal__MaxChatFileMegabytes` | The largest file members can share in a chat | `25` |
| `Portal__ChatFileDays` | Days a file shared in a chat is kept; `0` keeps them | `90` |
| `Portal__DataDirectory` | Where the data folder is | `/data` in Docker |
| `Database__Provider` | `Sqlite`, `MySql` or `SqlServer` | `Sqlite` |
| `Database__ConnectionString` | How to reach the database server | a file in the data folder |
| `Smtp__Host`, `Smtp__Port` | The mail server and its port | none, port `587` |
| `Smtp__UserName`, `Smtp__Password` | The mail account | empty |
| `Smtp__From` | The sender, such as `Portal <noreply@yourchurch.org>` | `Cantibeam Portal <portal@localhost>` |
| `Smtp__Security` | `StartTls` (port 587), `SslOnConnect` (port 465) or `None` | `StartTls` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` behind a reverse proxy, such as Caddy or Azure | off |

After changing a setting, restart the portal: `docker compose up -d`.

## 4. E-mail

The portal needs working e-mail: new owners confirm their address with a link, and people are invited by e-mail.

- Ask your e-mail provider for the **SMTP server name**, the **port** and whether it uses **STARTTLS (587)** or
  **SSL/TLS (465)**.
- Use the server name that is on the server's **certificate**. Shared hosting often gives a name of its own, such
  as `shared12.provider.net`; a name of your own domain that points to the same server is refused when the
  certificate does not mention it.
- Set `Smtp__From` to an address of the same account, so the mail is not marked as spam.

Without `Smtp__Host`, the portal does not send mail but writes each message as a file into `data/mail`. That is
handy for a test installation: open the `.eml` file to find the link.

**Test it:** on the sign-in page, choose *Forgot your password?* and enter your own address. If nothing arrives,
look at the portal's log (`docker compose logs portal`) for a line starting with *Sending the ... e-mail failed*;
the line after it says why.

## 5. The first organisation

1. Open the portal and choose *Register your church or organisation*.
2. Fill in the name of your church, your name, your e-mail address and a password.
3. Open the link in the confirmation e-mail, then sign in. You are now the **owner**.
4. Invite the others on the *Organisation* page.

**A portal for your own church only:** after registering, set `Portal__RegistrationEnabled` to `false` and restart.
Nobody can register a new organisation any more; owners can still invite people.

**A portal for several churches:** leave registration on. Each church registers its own organisation; the data of
organisations is strictly separated. Fill in `Portal__Operator` and `Portal__PrivacyContact`, and agree with the
churches how you handle their data (in the EU: a data processing agreement).

### The administration pages

To help the churches on your portal, give yourself the administration pages: set `Portal__AdminEmail` to your own
e-mail address and restart. The pages are at `/admin`, for example `https://portal.yourchurch.org/admin`. Without the
setting they do not exist.

1. When it starts, the portal mails that address a link. This needs `Portal__PublicUrl` and a working mail server;
   otherwise open `/admin/login` and ask for the link there.
2. Open the link, choose a password and scan the QR code with an authenticator app on your phone. Both are required.
3. Sign in at `/admin/login` with the address, the password and a code from the app.

What you can do there:

- **Organisations**: see every organisation with its members and how much it holds, rename it, block it, delete it and
  read its activity log. Deleting works as for an owner: everything is removed after 14 days, and until then you or an
  owner can cancel it. While an organisation is blocked, its members cannot use the portal, its linked apps do not
  sync and its shared links are off; nothing is removed.
- **Accounts**: find a person by name or e-mail address, give the account another e-mail address, send a link to
  choose a new password, turn off two-step verification for someone who lost their phone, and lift a lock-out. You
  never see or set a password.
- **E-mail addresses**: a list of the owners' addresses, or everyone's, to write to about the portal itself.
- **Reports**: what members reported in the chat. You get an e-mail when there is a new report; the e-mail holds
  none of it. A report shows who reported whom, in which group, the reason, the explanation and, when the member
  sent it along, the text of the message. You cannot open a chat. Act through the organisation or the account, or
  ask the organisation's owners to remove the member, then choose *Mark as handled*. Handled reports are deleted
  after 90 days, every report after a year. Without administration pages, reports are mailed to the owners of the
  organisation instead.

Good to know:

- The administrator is not a member of any church. The pages show no schedules, songs or files, and the
  administrator's sign-in opens nothing else in the portal.
- Everything you change is written to the activity log of that organisation, where its owners read it as *Portal
  administrator*. The person gets an e-mail when their address is changed or two-step verification is turned off.
- Lost your password or phone? Choose *Send the link* on `/admin/login`. The new link replaces both.
- Another address in `Portal__AdminEmail`, and a restart, removes the old administrator at once; the new one gets a
  link.
- A session ends after an hour without use, and five wrong attempts lock the sign-in for 15 minutes.
- For extra protection, set `Portal__AdminHost` to a host name of its own, such as `admin.portal.yourchurch.org`, and
  point that name at the portal too. The pages then answer only on that name, so your reverse proxy or firewall can
  limit who reaches them.

## 6. Keys and backups

The data folder holds:

| Folder or file | Contents |
| --- | --- |
| `portal.db` | The database (when SQLite is used) |
| `organisations/` | The files of each organisation, encrypted |
| `keys/master.key` | The master key that protects the files |
| `keys/dataprotection/` | The keys of sign-in cookies |
| `mail/` | Mail that was not sent (only without an SMTP server) |

**Back up the whole data folder**, for example every night. With SQLite, stop the portal for a moment or use
`sqlite3 portal.db ".backup backup.db"` for a consistent copy of the database.

**The master key** is created on the first start. Whoever has both the data folder and the master key can read the
files. For more separation, keep the key elsewhere:

1. Create a key **before** the first start: `openssl rand -base64 32`.
2. Store it in a password manager or secret store.
3. Pass it as `Portal__MasterKey`.

Losing the master key makes all stored files unreadable. Changing it later also makes existing files unreadable,
so choose before files are uploaded. The portal has no way to change the master key: this is an accepted risk, so
a good backup of the key matters as much as the backup of the data:

- Keep a copy of the master key **apart from** the data backup (for example in a password manager or a safe), so a
  stolen backup alone cannot be read, and a lost server can still be restored.
- When the key is passed as `Portal__MasterKey`, it is **not** in the data folder: a backup of the folder alone
  cannot be restored without it.
- Test a restore now and then, with the key from where you keep it.

## 7. Updating

The portal updates its database by itself when it starts.

```sh
docker compose pull
docker compose up -d
```

Make a backup first. Images:

- `ghcr.io/dib0/cantibeam-portal:latest`: the newest release.
- `ghcr.io/dib0/cantibeam-portal:<version>`: a fixed version, for example `2026.4`.
- `ghcr.io/dib0/cantibeam-portal:test`: the development version; only for testing.

## 8. Other ways to run it

### With MySQL or SQL Server

For larger installations, use a database server. The files stay in the data folder, so still map it.

```yaml
      Database__Provider: MySql
      Database__ConnectionString: "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

```yaml
      Database__Provider: SqlServer
      Database__ConnectionString: "Server=db;Database=cantibeam;User Id=cantibeam;Password=...;TrustServerCertificate=True"
```

### Moving to another database

The portal can copy everything in its database to another one, for example from SQLite to MySQL, or back.

1. Make a backup and stop the portal.
2. Run the portal's image once with the command `copy-database`. The settings say where the data is now; `--to`
   and `--to-connection` say where it goes:

```sh
docker run --rm -v ./data:/data \
  -e Database__Provider=Sqlite \
  ghcr.io/dib0/cantibeam-portal:latest \
  copy-database --to MySql --to-connection "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

3. Change `Database__Provider` and `Database__ConnectionString` to the new database and start the portal, with
   the same data folder and the same master key.

The target database must be empty; its tables are made for you. The files and the keys stay in the data folder
and are not copied. The old database is left as it was, so you can go back by restoring the old settings. To
copy to SQLite, use `--to Sqlite`: the database becomes `portal.db` in the data folder. A source other than the
one in the settings is given with `--from` and `--from-connection`.

### On Azure App Service

1. Create a Web App for Containers (Linux) with the image `ghcr.io/dib0/cantibeam-portal:latest`.
2. Add the settings as *Application settings*, plus `WEBSITES_PORT=8080` and
   `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
3. Mount an Azure Files share at `/data`.
4. Turn on *ARR affinity* (the interactive pages keep a connection to one instance) and *WebSockets*.
5. Use `/health` as the health check path.
6. With more than one instance, use Azure SQL (`SqlServer`) and keep the master key in Key Vault.

### Without Docker

Install the ASP.NET Core 10 runtime, then build and run the portal:

```sh
dotnet publish src/Cantibeam.Portal -c Release -o /opt/cantibeam-portal
cd /opt/cantibeam-portal
ASPNETCORE_URLS=http://127.0.0.1:8080 Portal__DataDirectory=/var/lib/cantibeam-portal dotnet Cantibeam.Portal.dll
```

Run it as a service (systemd on Linux, a Windows service on Windows), behind a web server that provides HTTPS
(Caddy, nginx, IIS), and set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.

With nginx, pass the WebSocket upgrade on:

```nginx
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    client_max_body_size 1100m;
    proxy_request_buffering off;
}
```

### Several instances

With MySQL or SQL Server, several instances of the portal can run behind one load balancer, for more capacity or
to keep the portal up during an update:

- Every instance uses the same database, the same data folder (a shared volume) and the same master key.
- Turn on session affinity ("sticky sessions"): the interactive pages keep a connection to one instance.
- The hourly clean-up runs on one instance at a time, and the limits on account e-mails and registrations count
  for the portal as a whole. Nothing has to be set up for this.
- The limits on sign-in attempts, the token endpoint and the app API are counted by each instance on its own: with
  three instances, someone gets three times as many attempts. To keep them strict, set the limit in the load
  balancer or reverse proxy as well, for example with nginx:

```nginx
limit_req_zone $binary_remote_addr zone=portal_strict:10m rate=20r/m;

location ~ ^/(account|oauth/token) {
    limit_req zone=portal_strict burst=10 nodelay;
    proxy_pass http://portal_instances;
    # ...the same proxy_set_header lines as above
}
```

SQLite cannot be shared between instances: with SQLite, run one instance.

## 9. Linking the Cantibeam apps

On each computer with Cantibeam: *Tools > Portal...*, enter the portal's address and choose *Link*. The browser
opens; sign in and approve. Only owners, and members an owner allowed, can link an app. See the
[user guide](user-guide.md#linking-a-cantibeam-app).

### AI assistants (MCP)

Owners can turn on AI assistants for their organisation. Members then connect an AI system, such as Claude, to
`https://portal.yourchurch.org/mcp` (see the [user guide](user-guide.md#connecting-an-ai-assistant)). Nothing has
to be installed for this, but:

- the portal must be reachable over HTTPS from the internet: services such as Claude connect from their own
  servers, not from the user's computer;
- set `Portal__PublicUrl`, so the addresses the portal gives to AI systems are right;
- the reverse proxy must pass `/mcp`, `/oauth/...` and `/.well-known/...` on unchanged (Caddy does this by itself).

AI systems register themselves (OAuth dynamic client registration). Registrations that no connection uses are
removed after 90 days.

## 10. Troubleshooting

| Problem | What to check |
| --- | --- |
| The page does not load | `docker compose ps` and `docker compose logs`; is the domain name pointing to the server; are ports 80 and 443 open? |
| *Access denied* on the data folder at start | `sudo chown -R 1654 data` |
| Pages load, but buttons do nothing | The reverse proxy must pass WebSockets on (Caddy does this by itself). |
| Links in e-mails point to `localhost` or `http` | Set `Portal__PublicUrl`. |
| No e-mail arrives | See section 4. |
| Everyone gets *Too many attempts* | Behind a proxy, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, otherwise all visitors seem to come from the proxy's address. |
| *Portal:MasterKey must be 32 bytes in base64* | The key is not a valid key: create one with `openssl rand -base64 32`. |
| Uploads of large videos fail | Raise `Portal__MaxUploadMegabytes`, and the upload limit of the reverse proxy (`client_max_body_size` for nginx). |
| Is the portal healthy? | `https://portal.yourchurch.org/health` answers `Healthy`. |
| An AI system cannot connect | Has an owner turned AI assistants on? Open `https://portal.yourchurch.org/.well-known/oauth-protected-resource`: `resource` must be the `https://.../mcp` address. If not, set `Portal__PublicUrl`. |
