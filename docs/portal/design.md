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
- Owner: organisation settings and logo, members, invitations, app links, retention, LLM key, deletion. There can be several
  owners; the last owner cannot be demoted or removed.
- Member: plans schedules, edits songs, writes notes, chats; may link a Cantibeam app when an owner allowed it.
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

## Chat (`/chat`, `/chat/api`, `/api/v1/member/chat`)

Members of one organisation write each other, one to one or in groups, in the portal and in the mobile app.
Messages and shared files are end-to-end encrypted: the portal stores and forwards them but cannot read them.

- **Groups.** Any member makes a group and is its admin. Admins rename the group, add and remove members, make
  other members admin and delete the group; every member may leave. When the last admin leaves, the member who is
  longest in the group becomes admin; the last member leaving deletes the group. A direct chat is a chat of two
  members and exists once for each pair.
- **Groups for a service.** A group can be made for a schedule (from the schedule's page, *Chat about this
  service*): its name and the members with a task are filled in. It is deleted when the schedule is deleted for
  good (by hand from the trash, or by retention), and shows that day.
- **Name and photo.** The name is the member's display name. A profile photo is a JPEG, PNG or WebP of at most
  300 kB (checked by its first bytes), which the browser or phone scales to 256 pixels first. An owner sets a logo
  or photo for the organisation in the same way (kept in shape, at most 512 pixels); it shows in the menu bar, on
  the organisation's page and on the app's overview.
- **Keys.** Each member has a P-256 key pair (ECDH), made on the device. The private key is encrypted with a key
  from the member's **chat password** (PBKDF2-HMAC-SHA256, 600,000 iterations, AES-256-GCM) and kept by the portal
  in that form, so every device of the member opens it with the chat password. The portal never gets the password
  and cannot reset it. A browser keeps the opened key as a non-extractable key in IndexedDB (until *Lock chats*),
  a phone in its protected storage (until locking or unlinking).
- **Chat keys.** Each chat has an AES-256 key with a version. It is given to each member in an envelope: a
  one-time P-256 key, ECDH with the member's public key, HKDF-SHA256, AES-256-GCM, bound to the chat and the
  version. After a member leaves or is removed, the next device that writes makes a new key (version + 1) for
  those who remain; someone added later cannot read what was written before. A member who has chat keys but not
  the chat's key yet (they had no chat password when they were added, or set a new one) gets it from the first
  other member's device that has it and is open.
- **Messages** are AES-256-GCM under the chat's key, bound to the chat, the key version and the sender. Files are
  encrypted on the device with a key of their own, which travels in the message; the portal stores the ciphertext
  with the organisation's file encryption on top. Unsent uploads are removed after a day, files after
  `Portal:ChatFileDays`.
- **The chat page** is drawn by a script in the browser (`wwwroot/js/chat`), not by Blazor Server, so decrypted
  text never passes the server. It calls `/chat/api` with the sign-in cookie and the antiforgery token; the app
  calls the same routes under `/api/v1/member/chat` with its token. Both poll every few seconds while a chat is
  open. Nothing is pushed: for notifications the app asks the portal for news itself, every 30 seconds while it
  is open and about every 15 minutes (the phone decides) while it is closed, and shows the chat's name and a count.
- **Security code.** Each member's public key has a code of thirty digits. Two members who compare codes (in
  person or on the phone) know that the portal did not hand out another key.

- **Blocking.** A member can block another member of the organisation (`ChatBlock`). Neither can then start a
  direct chat with the other or write in the one they have. In groups nothing changes on the portal: the
  blocker's own devices leave the blocked member's messages out. The blocked member is not told, but gets a
  refusal when writing directly.
- **Reporting.** A member can report another member of a chat, or one of their messages (`ChatReport`): a reason
  (spam, harassment, inappropriate, other), an optional explanation and, only when the reporter leaves the box
  ticked, the message's text, which the reporter's device decrypted and sends in the clear. The portal cannot
  check that text against the message. A report goes to the organisation's owners: it shows under *Reports from
  the chat* on the Organisation page, and a mail without the report's content tells them there is one. An owner
  who is reported gets no mail about it, does not see that report and cannot mark it; with no other owner,
  nobody reads it. The portal administrator has no part in this. A member sends at most 10 reports a day.
  Handled reports are deleted after 90 days, every report after a year.

What the portal can see: who is in which chat, group names, when and how much is written, the size of files.
What this design does not give: messages are not signed and there is no forward secrecy (no ratchet), so someone
who obtains a chat's key can read that version's messages; a portal that is taken over could hand a member a false
public key or add a member, which shows as a line in the chat and in the security codes, but is not prevented. A
forgotten chat password means new keys: earlier messages come back only when another member's device hands over
the chat's keys.

| Method and path (under both prefixes) | Purpose |
| --- | --- |
| `GET /me`, `PUT /identity`, `PUT /name`, `PUT`/`DELETE /photo`, `GET /photo/{userId}` | The member's chat account, keys, name and photo |
| `GET`/`PUT /logo` | The organisation's logo (`PUT`: owners) |
| `GET /choices` | Members to write to, coming services |
| `GET`/`POST /conversations`, `GET`/`PATCH`/`DELETE /conversations/{id}` | Chats: list, make, read, rename, delete |
| `POST /conversations/{id}/members`, `PATCH`/`DELETE /conversations/{id}/members/{memberId}` | Add, make admin, remove or leave |
| `POST /conversations/{id}/keys` | Envelopes for a new key version, or for members who wait for the current one |
| `GET`/`POST /conversations/{id}/messages`, `POST /conversations/{id}/read`, `DELETE /messages/{id}` | Read (paged), write, mark read, delete |
| `POST /conversations/{id}/files`, `GET /files/{id}` | Encrypted files |
| `PUT`/`DELETE /blocks/{userId}` | Block a member, or take the block away |
| `POST /reports` | Report a member of a chat, or a message |

## Configuration

`appsettings.json`, overridden by environment variables (`__` separates sections), for example:

| Setting | Environment variable | Default |
| --- | --- | --- |
| `Portal:DataDirectory` | `Portal__DataDirectory` | `./data` (`/data` in Docker) |
| `Portal:PublicUrl` | `Portal__PublicUrl` | taken from the request |
| `Portal:RegistrationEnabled` | `Portal__RegistrationEnabled` | `true` |
| `Portal:MasterKey` | `Portal__MasterKey` | generated in `<data>/keys` |
| `Portal:MaxChatFileMegabytes` | `Portal__MaxChatFileMegabytes` | `25` (the largest file shared in a chat) |
| `Portal:ChatFileDays` | `Portal__ChatFileDays` | `90` (days a shared file is kept; `0` keeps them) |
| `Database:Provider` | `Database__Provider` | `Sqlite` (`MySql`, `SqlServer`) |
| `Database:ConnectionString` | `Database__ConnectionString` | `Data Source=<data>/portal.db` |
| `Smtp:Host`, `Port`, `UserName`, `Password`, `From`, `Security` | `Smtp__Host` ... | none: mail is written to `<data>/mail` |
