# Cantibeam Portal: design

The portal is a self-hosted web application (GPL-3.0, same repository) where the people of one church
plan services together and keep the libraries of their Cantibeam installations in step.

- Test: `portal-test.cantibeam.com`, image `ghcr.io/dib0/cantibeam-portal:test`, built on every push to `Development`.
- Production: `portal.cantibeam.com`, image `ghcr.io/dib0/cantibeam-portal:<version>` and `:latest`, built when a release is published.

## Decisions

| Topic | Decision | Why |
| --- | --- | --- |
| Web UI | ASP.NET Core Blazor Web App: static server rendering for account pages, interactive server rendering for the planner | One language and model set with the desktop app; the schedule lock and "who is editing" need a live connection, which interactive server gives for free. |
| MVVM | Every page has a view model (CommunityToolkit.Mvvm, the same as the desktop app); `.razor` files only bind | Testable without a browser, same pattern as `Cantibeam.App`. |
| Accounts | ASP.NET Core Identity on EF Core, with an Argon2id `IPasswordHasher` | Identity already does lockout, TOTP, recovery codes and reset tokens correctly; only the hash is replaced. |
| Databases | EF Core, providers SQLite (default, file in the data directory), MySQL (Oracle `MySql.EntityFrameworkCore`, the only provider for EF Core 10) and SQL Server; one migrations assembly per provider; `Database.Migrate()` at start | EF migrations are provider specific. |
| App linking | OAuth 2.0 authorisation code with PKCE and a loopback redirect (RFC 8252, RFC 7636); opaque access tokens (1 hour) and rotating refresh tokens, stored as SHA-256 hashes | The standard for native apps; no client secret in the desktop app; a link is revoked by deleting its refresh token family. |
| File storage | `<data>/organisations/<id>/files/<fileId>.bin`, AES-256-GCM in 64 KiB chunks; one data key per organisation, wrapped by a master key (`Portal:MasterKey`, or generated once into `<data>/keys/master.key`) | Large videos stream without being loaded into memory; a stolen data directory without the master key is useless; deleting the organisation's key makes its files unreadable. |
| Schedule storage | Items are stored as the JSON of the desktop schedule format (`ScheduleItemTypes`), media as `portal-file:<id>` | One item model (Core), export is the normal `.cbschedule` file that every Cantibeam opens. |
| Translations | English text is the key, `Languages/<lang>.json` per language, same as the desktop app; a test fails on missing or stale texts | Same workflow as the app. |
| Sync conflicts | Per record, last change wins (by modification time from the device that made it); deletions are kept as tombstones for 90 days | Songs are rarely edited in two places at once; simple and predictable. |

## Layers

```
Cantibeam.Core                 songs, lyrics formatting, schedule items, schedule file format
Cantibeam.Ai                   LLM client, lyrics translation (used by the portal with the organisation's key)
Cantibeam.Sync                 API contracts (DTOs), sync engine and HTTP client used by the desktop app
Cantibeam.Portal.Data          EF Core entities and PortalDbContext (no provider)
Cantibeam.Portal.Data.Sqlite   migrations per provider
Cantibeam.Portal.Data.MySql
Cantibeam.Portal.Data.SqlServer
Cantibeam.Portal.Services      business rules: organisations, members, schedules, locks, notes, files, sync, retention, mail
Cantibeam.Portal               ASP.NET Core host: Blazor components + view models, OAuth and sync API endpoints
```

Every query in the services layer goes through `PortalDb` (`OpenForMemberAsync`, `For`): an organisation id taken from the signed-in
user (or the app link's token), never from the request. Entities that belong to an organisation carry its id and
a global query filter on it, so a forgotten `Where` cannot leak data between organisations.

## Roles and rules

- A user belongs to exactly one organisation. Removing a member deletes the account at once.
- Owner: organisation settings, members, invitations, app links, retention, LLM key, deletion. There can be several
  owners; the last owner cannot be demoted or removed.
- Member: plans schedules, edits songs, writes notes; may link a Cantibeam app when an owner allowed it.
- Deleting an organisation marks it; for 14 days an owner can restore it, after that a background job removes the
  data, the files and every account.

## Schedules

- A schedule has a date, a title, a status (Draft or Final) and items.
- Editing takes a lock (user, expiry 2 minutes, renewed every 30 seconds while the editor is open). Others see who
  is editing and can only read.
- Cantibeam apps download only Final schedules by themselves (the schedule for today on start). A user can still pick any schedule, draft or final, in the app to download it, and save changes made in the app back over it (*File > Save schedule to the portal*): refused when the schedule changed on the portal since it was downloaded or is being edited there, in which case the app offers to send it as a new draft. Every schedule can also be downloaded from the portal as a `.cbschedule` package.
- Retention: a schedule, with its files, is deleted `RetentionDays` (default 14, set by an owner) after its date.

## Sync API (`/api/v1`, bearer token of an app link)

| Endpoint | Purpose |
| --- | --- |
| `GET  /api/v1/link` | Who and which organisation the link belongs to |
| `DELETE /api/v1/link` | The app removes its own link |
| `POST /api/v1/sync/songs` | Sends changed songs and tombstones since the last sync, receives the portal's changes since then |
| `GET  /api/v1/library/{bible\|media}` | Manifest of library files (name, size, SHA-256, modified, deleted) |
| `PUT  /api/v1/library/{kind}/{name}` | Upload a library file (`X-Modified` header: its write time) |
| `GET  /api/v1/library/{kind}/{name}` | Download a library file |
| `DELETE /api/v1/library/{kind}/{name}` | Delete a library file |
| `POST /api/v1/sync/usage` | Upload song uses (by device id + local row id, so a resend is harmless), receive the organisation's other uses |
| `GET  /api/v1/schedules?from&to[&drafts=true]` | Final schedules in a date range; with `drafts=true` also drafts |
| `GET  /api/v1/schedules/{id}/package` | The schedule as a `.cbschedule` file |
| `POST /api/v1/schedules?date&title` | Upload a local schedule as a draft (only when the user asks) |
| `PUT  /api/v1/schedules/{id}/package?version` | Replace a schedule's items with those of a local schedule (only when the user asks); 409 when it changed after `version` or someone is editing it |

## In the app (`Cantibeam.Sync/Client`, Tools > Portal)

- **Linking**: `PortalLinker` opens the consent page in the browser and receives the code on a one-off listener at
  `http://127.0.0.1:<random port>/callback` (RFC 8252, PKCE S256, `state` checked). The refresh token is kept in
  the settings, protected with DPAPI (`AppSettings.PortalToken`); the access token stays in memory.
- **Syncing**: `PortalSync` runs `SyncEngine` on start and every 10 minutes, one at a time; the status bar shows
  the result and its button syncs at once. Songs and usage page through the cursors; Bible and media files are
  compared with their hashes at the last sync (`portal-sync.json` in the data folder), so a deletion on either side
  is carried over and a file changed on both sides goes to the newer one. A refused refresh token means the link
  was removed: the token is forgotten and the status shows Not linked.
- **Schedules**: on start the app offers today's Final schedule. The Portal window lists any date range (drafts
  optional), downloads into the schedules folder (default `Documents\Cantibeam`) and opens it. The open schedule
  is sent to the portal only with *Send as draft*.

## Configuration

`appsettings.json`, overridden by environment variables (`__` separates sections), for example:

| Setting | Environment variable | Default |
| --- | --- | --- |
| `Portal:DataDirectory` | `Portal__DataDirectory` | `./data` (`/data` in Docker) |
| `Portal:PublicUrl` | `Portal__PublicUrl` | taken from the request |
| `Portal:RegistrationEnabled` | `Portal__RegistrationEnabled` | `true` |
| `Portal:MasterKey` | `Portal__MasterKey` | generated in `<data>/keys` |
| `Database:Provider` | `Database__Provider` | `Sqlite` (`MySql`, `SqlServer`) |
| `Database:ConnectionString` | `Database__ConnectionString` | `Data Source=<data>/portal.db` |
| `Smtp:Host`, `Port`, `UserName`, `Password`, `From`, `Security` | `Smtp__Host` ... | none: mail is written to `<data>/mail` |
