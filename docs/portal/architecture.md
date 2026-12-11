# Cantibeam Portal: Software Architecture Document

| | |
| --- | --- |
| System | Cantibeam Portal, and the portal client in the Cantibeam desktop app |
| View model | Kruchten's 4+1 view model: logical, process, development and physical views, tied together by scenarios |
| Status | Describes the `Portal` branch as of December 2026 |
| Related | [design.md](design.md) (decisions and API), [deployment.md](deployment.md) (running it), [development.md](development.md) (working on it) |

## 1. Introduction

### 1.1 Purpose

This document describes the architecture of the Cantibeam Portal: the parts it consists of, how they work
together at run time, how the code is organised and how the system is deployed. It is written for developers who
change the portal, for administrators who run it and for reviewers who assess its quality and security.

### 1.2 Scope

Cantibeam is a free (GPL-3.0) desktop application that churches use to project song lyrics, Bible texts and
media during services. The **portal** is a self-hostable web application that adds what a single desktop
installation cannot do:

- people of one church plan service schedules together, in the browser;
- the song, Bible and media libraries of all Cantibeam installations of a church are kept in step;
- song usage statistics of all installations are collected and can be downloaded;
- a Cantibeam installation downloads the day's schedule when it starts;
- when an owner turns it on, members connect an AI assistant (an MCP client such as Claude) that reads the
  library and creates or adds to schedules for them, but can never delete anything.

The scope of this document is the portal itself and the portal client inside the desktop app
(`Cantibeam.Sync/Client`). The desktop app's projection features are out of scope.

### 1.3 Definitions

| Term | Meaning |
| --- | --- |
| Organisation | A church or other group on the portal. All data belongs to exactly one organisation. |
| Owner | A member who manages the organisation: settings, members, invitations, app links, deletion. |
| Member | A person in an organisation who plans schedules, edits songs and writes notes. |
| Schedule | The order of a service: a date, a title, a status (Draft or Final) and items (songs, Bible passages, media, presentations). |
| App link | The connection between one Cantibeam desktop installation, or one AI assistant, and an organisation, made with OAuth. Its kind says which. |
| AI assistant | An AI system (an MCP client) that a member connected to the portal's MCP server at `/mcp`; it acts as that member. |
| Library | The songs, Bibles and media files of an organisation, kept in step with its linked apps. |
| Operator | Whoever runs a portal installation (for example a church, or cantibeam.com for portal.cantibeam.com). |
| Data key | The per-organisation AES-256 key that encrypts its files, stored wrapped by the master key. |
| Master key | The key of a portal installation that wraps every data key. |

## 2. Architectural goals and constraints

| Goal or constraint | Consequence for the architecture |
| --- | --- |
| Self-hostable by small churches, also without IT staff | One process, one container image, SQLite in a single data directory by default; no message broker, cache or search server. |
| Also runs on Azure or with a database server | MySQL and SQL Server are supported through EF Core; settings can all be overridden with environment variables. |
| Strict separation of organisations | Every organisation-owned entity has a global query filter; the organisation always comes from the signed-in user or the app token, never from the request. |
| Minimal data, data stays the organisation's | No tracking, no external resources, retention periods, immediate account deletion, encrypted files. |
| Accessible (WCAG 2.1 AA) for blind and visually impaired users | Server-rendered HTML with semantic elements, labels, live regions, focus management after navigation, high contrast. |
| Multilingual (en, nl, de, fr, es) | English text is the translation key; a test fails on any untranslated text. |
| Reuse of the desktop app's model | `Cantibeam.Core` (songs, lyrics formatting, schedule items and file format) and `Cantibeam.Ai` are shared. |
| Open source, .NET 10 | ASP.NET Core with Blazor, EF Core, ASP.NET Core Identity; no closed components. |
| Testability, coverage above 90 % | MVVM with view models that need no browser; services without web dependencies; an in-memory test host for end-to-end tests. |

## 3. Use case view (the "+1": scenarios)

The scenarios below drive and validate the other four views. Each one names the elements it touches, so it can be
traced through them.

```mermaid
flowchart LR
    Visitor((Visitor)) --> Register[Register an organisation]
    Owner((Owner)) --> Invite[Invite members]
    Owner --> Manage[Manage organisation, retention, AI key]
    Owner --> Delete[Delete or restore the organisation]
    Member((Member)) --> Plan[Plan a schedule]
    Member --> Songs[Edit and translate songs]
    Member --> Notes[Write notes]
    Member --> Stats[Download song statistics]
    Member --> Link[Link a Cantibeam app]
    Owner --> Assist[Turn AI assistants on or off]
    Member --> Connect[Connect an AI assistant]
    Assistant((AI assistant)) --> PlanAi[Read the library, create and add to schedules]
    App((Cantibeam app)) --> Sync[Sync libraries and statistics]
    App --> Today[Get today's Final schedule]
    Job((Retention job)) --> Clean[Remove expired data]
```

### S1 Register an organisation

A visitor fills in the registration form (`Register.razor`). `OrganisationService.RegisterAsync` creates the
organisation with a new wrapped data key (`KeyRing`) and its first owner (Identity, Argon2id hash).
`EmailConfirmationService` mails a confirmation link; until it is opened, sign-in is refused. Unconfirmed
registrations are removed after 7 days by the `RetentionJob`.

### S2 Invite and join

An owner enters an address on the organisation page. `MemberService.InviteAsync` stores a SHA-256 hash of a random
token and mails the link. The invitee opens it (`Invitation.razor`), picks a name and a password and is signed in
as a member of that organisation only.

### S3 Plan a schedule together

A member opens a schedule (`ScheduleEdit.razor`, `ScheduleEditorViewModel`) over an interactive Blazor Server
circuit. Editing takes a lock in the database (`ScheduleService.AcquireLockAsync`, 2 minutes, renewed every 30
seconds by the page). Others see who is editing and can only read. Saving checks the schedule's version
(optimistic concurrency), so a save based on an older version is refused. Media are streamed through
`OrganisationFiles` into encrypted files. A member marks the schedule Final when it is ready.

### S4 Link a desktop app

In the app (Tools > Portal), `PortalLinker` starts a listener on `127.0.0.1:<random port>`, then opens the browser
on `/oauth/authorize` with a PKCE S256 challenge and a random `state`. The member signs in and approves
(`Consent.razor`, `AppLinkService.CreateCodeAsync`). The browser is redirected to the loopback listener with a
one-time code, which the app exchanges at `/oauth/token` for an access token (1 hour) and a refresh token
(90 days, rotated at every use). The refresh token is stored with DPAPI in the app's settings.

### S4a Connect an AI assistant

An owner turns AI assistants on (`OrganisationService.SetMcpEnabledAsync`). A member adds the portal's `/mcp`
address as a connector in an AI system. The first call has no token, so `McpAuthentication` answers 401 with
`WWW-Authenticate: Bearer resource_metadata=...`. The AI system reads the protected resource metadata (RFC 9728)
and the authorization server metadata (RFC 8414), registers itself at `/oauth/register` (RFC 7591, a public client
with its redirect addresses) and opens `/oauth/authorize` with PKCE S256. The consent page shows the client's name
and where the browser goes back to; on approval the member's code is exchanged at `/oauth/token` as for the
desktop app. The link has the kind `Assistant`. Its tools (`PortalMcpTools`, through `AssistantPlanner`) run as the
member: search and read songs, list Bibles and media, list and read schedules, create schedules, change their date,
title and status, add items (song, Bible passage, text, countdown) and move them. There are no delete tools, and
every edit keeps all existing items: it takes the schedule's edit lock, inserts or moves, checks that no item went
missing and saves with the version. Turning assistants off deletes their links; the switch is also checked on
every call.

### S5 Sync

Every 10 minutes and at start, `PortalSync` runs `SyncEngine`: songs and usage records are exchanged through
cursors (`/api/v1/sync/songs`, `/api/v1/sync/usage`); Bible and media files are compared with the hashes known
at the last sync, so additions, changes and deletions on either side are carried over, and a file changed on both
sides goes to the newer one. The portal side is `SyncService`, reached through `SyncApiEndpoints`, which
authenticates the bearer token on every call.

### S6 Today's schedule at start

When the app starts, it lists today's schedules (`/api/v1/schedules`, Final only), offers the schedule and
downloads it as a `.cbschedule` package (`/api/v1/schedules/{id}/package`).

### S7 Remove a member, delete an organisation

An owner removes a member: the account, its notes, sessions and app links are deleted at once; open pages lose
access within a minute (`RevalidatingStateProvider`), API calls at once (`AppLinkService.AuthenticateAsync`). An
owner deletes the organisation: it is marked, can be restored for 14 days, and is then removed with every account,
record and file by the `RetentionJob`.

### S8 Retention

Every hour the `RetentionJob` removes schedules (with their notes and files) `RetentionDays` after their date,
organisations past their restore period, unconfirmed registrations, expired codes and tokens, tombstones older
than 90 days, activity log entries older than a year, and registered AI clients that no link used for 90 days.

## 4. Logical view

The logical view shows the functional elements and their responsibilities, independent of how they are packaged.

```mermaid
flowchart TB
    subgraph Presentation
        Pages[Blazor pages and account pages]
        VMs[View models]
        Api[Sync API, OAuth endpoints and metadata, downloads]
        Mcp[MCP server: PortalMcpTools, McpAuthentication]
    end
    subgraph Business["Business services"]
        Org[OrganisationService]
        Mem[MemberService]
        Conf[EmailConfirmationService]
        Sch[ScheduleService]
        Note[NoteService]
        Song[SongLibraryService]
        Lib[LibraryService]
        Link[AppLinkService]
        Planner[AssistantPlanner]
        Sync[SyncService]
        Ret[RetentionJob]
    end
    subgraph Infrastructure
        Db[PortalDb / PortalDbContext]
        Files[OrganisationFiles / EncryptedFileStore]
        Keys[KeyRing]
        Mail[MailSender]
        Ai[Cantibeam.Ai LyricsTranslator]
        Ident[ASP.NET Core Identity]
    end
    subgraph Shared["Shared with the desktop app"]
        Core[Cantibeam.Core: songs, lyrics, schedule items and file format]
        Contracts[Cantibeam.Sync contracts]
    end
    Pages --> VMs --> Business
    Api --> Business
    Mcp --> Business
    Business --> Infrastructure
    Business --> Core
    Api --> Contracts
    Files --> Keys
```

### 4.1 Domain model

```mermaid
erDiagram
    Organisation ||--o{ PortalUser : has
    Organisation ||--o{ Invitation : sends
    Organisation ||--o{ PortalSchedule : plans
    Organisation ||--o{ LibrarySong : owns
    Organisation ||--o{ LibraryFile : owns
    Organisation ||--o{ SongUseRecord : collects
    Organisation ||--o{ StoredFile : stores
    Organisation ||--o{ AppLink : links
    Organisation ||--o{ AuditEntry : records
    PortalUser ||--o{ AppLink : "made by"
    AppLink ||--o{ AppToken : has
    OAuthClient |o--o{ AppLink : "assistant of"
    PortalUser ||--o{ Note : writes
    PortalSchedule ||--o{ Note : "is about"
    PortalSchedule ||--o{ StoredFile : "media of"
    LibraryFile |o--o| StoredFile : content
```

| Entity | Holds | Notes |
| --- | --- | --- |
| `Organisation` | Name, language, retention days, wrapped data key, AI settings (key encrypted with the data key), AI assistants switch, change counter, deletion request | The unit of separation. |
| `PortalUser` | Identity account plus display name, language override, owner and "may link apps" flags | Belongs to exactly one organisation. |
| `Invitation` | Address, token hash, expiry (7 days) | |
| `PortalSchedule` | Date, title, status, items as schedule-format JSON, version, lock holder and expiry | Media items refer to `portal-file:<id>`. |
| `Note` | Author, recipient, optional schedule, text (at most 4000 characters), read time | |
| `LibrarySong` | The song (title, author, CCLI, lyrics, translations), modification time, change version, deleted flag | Keyed by (organisation, id) so restored libraries keep their ids. |
| `LibraryFile` | Kind (Bible or media), name, size, SHA-256, modification time, change version, deleted flag | Content in a `StoredFile`. |
| `SongUseRecord` | Song title, author, CCLI, copyright, time used, sending app link | Keyed by (organisation, device-made id), so a resend is harmless. |
| `StoredFile` | File name, content type, size, hash | Content encrypted on disk. |
| `AppLink`, `AppToken`, `AuthorisationCode` | Kind (desktop app or AI assistant), device or assistant name, client id, user, last seen; token and code hashes with expiry | Deleting a link deletes its tokens. Codes and refresh tokens only work for the client they were issued to. |
| `OAuthClient` | Client id, name, registered redirect addresses, last use | AI systems that registered themselves; not tied to an organisation until a member approves one. Removed after 90 days unused. |
| `AuditEntry` | Time, actor (id and name at the time), action, subject (an address, device or schedule) | The activity log owners see; kept for a year. |

### 4.2 Responsibilities

| Element | Responsibility |
| --- | --- |
| Pages (`Components/`) | Markup only: bind to a view model, no business logic. Account pages are server-rendered forms. |
| View models (`ViewModels/`) | Page state and commands (CommunityToolkit.Mvvm); call services with the current user's id; turn `PortalException` into translated messages. |
| `OrganisationService` | Registration, settings, AI settings and translation configuration, deletion and restore, purge. |
| `MemberService` | Members, owners, "may link apps", invitations, removal, profile. |
| `EmailConfirmationService` | Confirmation mails, confirming, resending, purging unconfirmed registrations. |
| `ScheduleService` | Schedules, locks, versions, media, packages, the app's schedule list and upload, retention. |
| `NoteService` | Notes between members and about schedules, unread counts. |
| `SongLibraryService` | Songs, search, AI translation of lyrics. |
| `LibraryService` | Bible and media files in the browser, usage statistics and CSV. |
| `AppLinkService` | OAuth: client registration, request validation, codes, token exchange, rotation, authentication, link management, for the desktop app and AI assistants. |
| `AssistantPlanner` | What an AI assistant may do, as its member: read the library and schedules, create schedules, change date, title and status, add and move items. Never removes anything. |
| `PortalMcpTools`, `McpAuthentication` | The MCP server's tools (ModelContextProtocol.AspNetCore, stateless HTTP) and the bearer check in front of `/mcp`, which accepts assistant tokens only. |
| `OAuthMetadata` | Protected resource and authorization server metadata, and dynamic client registration. |
| `SyncService` | The sync API's logic: song and usage cursors, file manifests, uploads, downloads, schedules for apps. |
| `AuditLog` | The activity log: records sign-ins, lockouts, account, member, app link and settings changes and deleted schedules, in the same save as the action; lists them for owners. |
| `MailThrottle` | At most three account mails per address a day and `MaxRegistrationsPerHour` registrations an hour, in memory per instance. |
| `RetentionJob` | Hourly clean-up (S8). |
| `PortalDb` | Creates short-lived contexts for one organisation and checks that a user is (still) a member or owner. |
| `KeyRing` | Master key, data keys, encryption of small secrets. |
| `EncryptedFileStore` | Streams files into and out of AES-256-GCM chunked files. |
| `MailSender` | SMTP through MailKit, or `.eml` files when no server is set. |

## 5. Process view

The process view shows what runs concurrently and how requests flow.

### 5.1 Processes and threads

The portal is **one operating system process** (Kestrel), with:

- **HTTP requests**: account pages (static server rendering), the OAuth endpoints, the sync API, the MCP server
  (stateless: every request carries its token) and downloads.
  Each request gets a DI scope.
- **Blazor Server circuits**: one per open interactive page, over a WebSocket (SignalR). A circuit keeps its view
  models in memory as long as the page is open. Services open a new `PortalDbContext` per operation, so a long-lived
  circuit never holds a database context.
- **Hosted service** `RetentionJob`: starts 30 seconds after start-up, then runs every hour.
- **Timers inside circuits**: the schedule editor renews its lock every 30 seconds; the authentication state is
  revalidated every minute.

The desktop app runs **its own background loop** (`PortalSync`, a `PeriodicTimer` of 10 minutes on a thread-pool
thread), which never overlaps itself and is awaited when the app closes.

### 5.2 Concurrency control

| Situation | Mechanism |
| --- | --- |
| Two people edit one schedule | Lock in the database (holder and expiry), checked on every save and status change. An AI assistant takes the same lock for each change and is refused while anyone, its own member included, edits the schedule. |
| A stale editor saves | The schedule's `Version` is a concurrency token: the save is refused. |
| Two apps sync at once | Each organisation has a `ChangeCounter` concurrency token; `PortalDb.RetryOnConflictAsync` retries up to five times, so change versions stay unique and ordered. |
| A refresh token is replayed | The token is marked used at the first exchange; a second use revokes the whole link. |
| Several instances start at once | The master key file is created with `FileMode.CreateNew`; migrations run before requests are served. |

### 5.3 Sign-in and API call flows

```mermaid
sequenceDiagram
    participant B as Browser
    participant P as Portal
    participant D as Database
    B->>P: POST /account/login (form, antiforgery)
    P->>D: user by e-mail, Argon2id verify, lockout counter
    alt two-step verification on
        P-->>B: redirect /account/login-2fa
        B->>P: POST code (TOTP or recovery code)
    end
    P-->>B: Set-Cookie .Cantibeam.Portal (HttpOnly, SameSite=Lax), redirect
    B->>P: GET / (interactive page)
    P-->>B: prerendered HTML, then WebSocket circuit
    loop every minute
        P->>D: compare security stamp
    end
```

```mermaid
sequenceDiagram
    participant A as Cantibeam app
    participant L as Loopback listener (app)
    participant B as Browser
    participant P as Portal
    A->>L: listen on 127.0.0.1:random
    A->>B: open /oauth/authorize?client_id&redirect_uri&code_challenge&state
    B->>P: sign in and approve (consent page)
    P-->>B: redirect 127.0.0.1:port/callback?code&state
    B->>L: GET /callback?code&state
    L->>A: code (state checked)
    A->>P: POST /oauth/token (code, code_verifier)
    P-->>A: access token (1 h), refresh token (90 d)
    loop every 10 minutes
        A->>P: POST /api/v1/sync/songs (Bearer)
        A->>P: GET/PUT/DELETE /api/v1/library/...
        A->>P: POST /api/v1/sync/usage
    end
```

```mermaid
sequenceDiagram
    participant C as AI system (MCP client)
    participant B as Browser
    participant P as Portal
    C->>P: POST /mcp (no token)
    P-->>C: 401, WWW-Authenticate: Bearer resource_metadata
    C->>P: GET /.well-known/oauth-protected-resource, /.well-known/oauth-authorization-server
    C->>P: POST /oauth/register (name, redirect addresses)
    P-->>C: client_id
    C->>B: open /oauth/authorize?client_id&redirect_uri&code_challenge&state
    B->>P: sign in and approve (assistants must be on)
    P-->>B: redirect to the registered address with code and state
    B->>C: code
    C->>P: POST /oauth/token (code, code_verifier, client_id)
    P-->>C: access token (1 h), refresh token (90 d)
    C->>P: POST /mcp tools/call (Bearer)
    P-->>C: result, as the member
```

### 5.4 Error handling

Services throw `PortalException` with a kind (Invalid, NotFound, Forbidden, Conflict) and an English message that
is the translation key. View models show it translated; the sync API maps it to 400, 404, 403 or 409; downloads to
403 or 404. Unexpected exceptions go to the exception handler page (`/error`) outside development. Mail delivery
failures are logged and do not break the flow that sent the mail.

## 6. Development view

### 6.1 Projects and dependencies

```mermaid
flowchart BT
    Core[Cantibeam.Core]
    Ai[Cantibeam.Ai] --> Core
    Sync[Cantibeam.Sync] --> Core
    Data[Cantibeam.Portal.Data] --> Sync
    Sqlite[Cantibeam.Portal.Data.Sqlite] --> Data
    MySql[Cantibeam.Portal.Data.MySql] --> Data
    SqlServer[Cantibeam.Portal.Data.SqlServer] --> Data
    Services[Cantibeam.Portal.Services] --> Data
    Services --> Sync
    Services --> Ai
    Services --> Core
    Services --> Sqlite
    Services --> MySql
    Services --> SqlServer
    Web[Cantibeam.Portal] --> Services
    App[Cantibeam.App] --> Sync
    App --> Core
```

| Layer | Project | May use | Must not use |
| --- | --- | --- | --- |
| Shared domain | `Cantibeam.Core`, `Cantibeam.Ai` | .NET only | Portal or app projects |
| Contracts and client | `Cantibeam.Sync` | Core | Portal projects (the app ships it) |
| Data | `Cantibeam.Portal.Data` (+ one migrations project per database) | EF Core, Identity stores, Sync contracts | Services, web |
| Business | `Cantibeam.Portal.Services` | Data, Sync contracts, Ai, Core | ASP.NET Core web types (except Identity) |
| Presentation | `Cantibeam.Portal` | Everything above | Direct `DbContext` use (always through services) |
| Tests | `tests/Cantibeam.Portal.Tests` | Everything | |

### 6.2 Conventions

- **MVVM**: every page has a view model; `.razor` files only bind. View models are tested without a browser,
  pages with bUnit, flows end to end with the ASP.NET Core test host.
- **Organisation scope**: services never take an organisation id from a caller who is a person; they start with
  `PortalDb.OpenForMemberAsync(userId, ownerOnly)`. The sync API gets the organisation from the token.
- **Defensive input handling**: lengths, file names (`LibraryPath`), dates, item counts and sizes are checked in
  the services, not only in the forms.
- **Translations**: English text is the key; `PortalTranslationTests` fails on missing, unused or mismatched texts.
- **Migrations**: one per database provider, generated with `dotnet ef`; a test fails on model changes without a
  migration.
- **Central package management**: versions in `Directory.Packages.props`.

### 6.3 Build and delivery

| Trigger | Workflow | Result |
| --- | --- | --- |
| Push to `main`, `v*` tags, pull requests | `.github/workflows/ci.yml` | Build and tests |
| Push to `Development` | `.github/workflows/portal.yml` | Portal tests, image `ghcr.io/dib0/cantibeam-portal:test` |
| Published release | `.github/workflows/portal.yml` | Image `:<version>` and `:latest` |

The image is built from `src/Cantibeam.Portal/Dockerfile`: an SDK stage publishes the portal, the runtime stage
(`mcr.microsoft.com/dotnet/aspnet:10.0`) runs it as a non-root user on port 8080 with `/data` as a volume.

## 7. Physical view

### 7.1 Single host or container (default)

```mermaid
flowchart LR
    subgraph Church["Church computers"]
        AppA[Cantibeam app]
        AppB[Cantibeam app]
        Browser[Browsers of members]
    end
    subgraph Host["Server or container host"]
        Proxy[Reverse proxy with HTTPS]
        Portal[Cantibeam Portal container, port 8080]
        Data[("/data volume: portal.db, organisations/*/files, keys/, mail/")]
    end
    Smtp[SMTP server]
    AiSvc[AI service chosen by an owner]
    Assistant[AI assistant a member connected]
    AppA -- HTTPS --> Proxy
    AppB -- HTTPS --> Proxy
    Browser -- HTTPS, WebSocket --> Proxy
    Proxy -- HTTP --> Portal
    Portal --- Data
    Portal -- SMTP STARTTLS --> Smtp
    Portal -- HTTPS, only on request --> AiSvc
    Assistant -- HTTPS, MCP --> Proxy
```

### 7.2 Azure or with a database server

- Azure App Service (Linux container) behind Azure's front end, `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
- `/data` on an Azure Files share (encrypted files, data protection keys).
- Azure SQL (`SqlServer`) or MySQL instead of SQLite; the master key in Key Vault, passed as `Portal__MasterKey`.
- Several instances are possible with a database server: locks, versions and tokens live in the database; the data
  protection keys are shared through the data directory. Blazor circuits need session affinity (ARR affinity).

### 7.3 Data at rest

| Data | Where | Protection |
| --- | --- | --- |
| Accounts, organisations, schedules, songs, notes, statistics | Database | Server access control; passwords as Argon2id (19 MiB, 2 iterations); tokens and codes as SHA-256 hashes; AI key encrypted with the organisation's data key |
| Files (media, Bibles, presentations) | `<data>/organisations/<id>/files/*.bin` | AES-256-GCM in 64 KiB chunks, per-file nonce prefix, chunk index and last-chunk flag authenticated |
| Data keys | Database (`Organisation.WrappedDataKey`) | AES-256-GCM with the master key |
| Master key | `<data>/keys/master.key` (mode 600) or `Portal__MasterKey` | File system or secret store |
| Cookie keys | `<data>/keys/dataprotection` | ASP.NET Core Data Protection |
| Unsent mail (no SMTP) | `<data>/mail/*.eml` | File system; for test installations only |

### 7.4 Network

| From | To | Protocol | Purpose |
| --- | --- | --- | --- |
| Browser | Portal | HTTPS, WebSocket | Pages and interactive circuits |
| Desktop app | Portal | HTTPS | OAuth token endpoint, sync API |
| AI assistant | Portal | HTTPS | OAuth metadata, registration and token endpoint, MCP server at `/mcp` |
| Browser | Desktop app | HTTP on 127.0.0.1 | OAuth redirect with the code, only during linking |
| Browser | AI system | HTTPS (or HTTP on the computer itself) | OAuth redirect with the code to the address the assistant registered |
| Portal | SMTP server | SMTP with STARTTLS or TLS | Invitations, confirmations, password resets |
| Portal | AI service | HTTPS | Lyrics translation, only when someone asks |

The browser loads nothing from other origins; the content security policy enforces this. Only the consent page
lets its form redirect to one more origin: that of the assistant's redirect address.

## 8. Quality attributes

| Attribute | How the architecture provides it |
| --- | --- |
| Security | Organisation filters on every query; membership re-checked on every service call; Argon2id; TOTP and recovery codes; lockout; rate limits on account forms, the token endpoint and the API; antiforgery on forms; strict content security policy, `nosniff`, `frame-ancestors 'none'`, `no-referrer`; PKCE everywhere, loopback redirects for the desktop app and registered redirects for assistants; tokens bound to their client and kind (assistant tokens never reach the sync API, desktop tokens never the MCP server); rotating refresh tokens with replay detection; AI assistants off by default and unable to delete; encrypted files. |
| Privacy | Data minimisation, no tracking or external resources, retention periods, immediate deletion of removed members, a privacy statement with operator and contact settings. |
| Accessibility | Semantic HTML, a skip link, focus moved to the new page's heading after navigation, labels on every field, `role="alert"` and `role="status"` for messages, a native disclosure for the account menu, contrast of at least 7:1 for text. |
| Usability | One-click linking from the app, plain language, translated texts, explicit sending of local schedules (never automatic). |
| Maintainability | Layers with one direction of dependency, MVVM, shared Core with the desktop app, high test coverage. |
| Portability | Three databases, plain container, all settings overridable by environment variables. |
| Availability | Health endpoint (`/health`), stateless HTTP API, idempotent sync (cursors, device-made ids), retries on write conflicts. |
| Performance | Files streamed in 64 KiB chunks (no full files in memory), indexed queries per organisation, paged sync. |

## 9. Constraints and known limitations

- **Single writer database for SQLite.** SQLite serialises writes; this suits one church or a small shared portal.
  Larger installations should use a database server.
- **Blazor Server needs a live connection.** Interactive pages stop working when the WebSocket drops; account pages
  and downloads do not depend on it.
- **Texts in the database are not encrypted separately** (only files and the AI key are); they rely on the
  protection of the database server and its backups.
- **Last change wins** for songs edited in two places between two syncs.
- **Client registration is open.** Any AI system can register itself; it gets nothing until a member approves it,
  registration is rate limited, and unused clients are removed after 90 days. A member who approves an assistant
  hands it their rights within the limits of the tools, and what it reads goes to that AI system.

These and other observations are assessed in the architecture and security reviews.
