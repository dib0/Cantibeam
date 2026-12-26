# Cantibeam: Software Architecture Document

| | |
| --- | --- |
| System | Cantibeam: the desktop app, the Cantibeam Portal and the libraries they share |
| View model | Kruchten's 4+1 view model: logical, process, development and physical views, tied together by scenarios |
| Status | Describes the `Development` branch as of December 2026 (version 2027.4) |
| Related | [portal/design.md](portal/design.md) (portal decisions and API), [portal/deployment.md](portal/deployment.md) (running the portal), [portal/development.md](portal/development.md) (working on the portal), [manual](manual) (the app's user manual) |

## 1. Introduction

### 1.1 Purpose

This document describes the architecture of Cantibeam: the parts it consists of, how they work together at run
time, how the code is organised and how the system is deployed. It is written for developers who change Cantibeam,
for administrators who install or run it and for reviewers who assess its quality and security.

### 1.2 Scope

Cantibeam is free (GPL-3.0) projection software for churches. It has two applications that share their domain
model:

- The **desktop app** (`Cantibeam.App`, Windows, Linux and macOS) projects song lyrics, Bible passages, pictures, video,
  audio, presentations, announcements and countdowns on a projector, a stage screen, phones and an NDI stream during
  services. It keeps its own library and works without any network. It imports from Quelea and other song programs,
  offers optional AI features, a remote control, a lyrics page and a local MCP server.
- The **portal** (`Cantibeam.Portal`) is a self-hostable web application that adds what a single installation
  cannot do:
  - people of one church plan service schedules together, in the browser;
  - the song, Bible and media libraries of all Cantibeam installations of a church are kept in step;
  - song usage statistics of all installations are collected and can be downloaded;
  - a Cantibeam installation downloads the day's schedule when it starts;
  - when an owner turns it on, members connect an AI assistant (an MCP client such as Claude) that reads the
    library and creates or adds to schedules for them, but can never delete anything.

A **mobile app** for Android and iOS (`Cantibeam.Mobile`, .NET MAUI) gives members the portal's planning pages on
a phone. It holds no data of its own: it is a client of the portal's member API.

All are in scope, together with the shared libraries (`Cantibeam.Core`, `Cantibeam.Ai`, `Cantibeam.Sync`) and the
importers. The portal is optional: the desktop app never depends on it during a service.

### 1.3 Definitions

| Term | Meaning |
| --- | --- |
| Operator (of the app) | The person who runs the desktop app during a service. |
| Schedule | The order of a service: items (songs, Bible passages, pictures, video, audio, presentations, announcements, countdowns). On the portal it also has a date, a title and a status (Draft or Final). |
| `.cbschedule` | The schedule file: a zip with `schedule.json` and, optionally, the media it uses. Both applications read and write it. |
| Preview, Live | The item the operator prepares, and the item that is on the projector. |
| Projector, stage view | The audience screen, and the musicians' screen with chords, clock, timers and messages. |
| Theme | Fonts, colours, background (colour, picture or video), shadow and position of slide text. |
| Lyrics page, remote | The app's web pages for phones: read-only lyrics and stage view, and a password-protected remote control. |
| Organisation | A church or other group on the portal. All portal data belongs to exactly one organisation. |
| Owner | A portal member who manages the organisation: settings, members, invitations, app links, deletion. |
| Member | A person in an organisation who plans schedules, edits songs and writes notes. |
| App link | The connection between one Cantibeam desktop installation, or one AI assistant, and an organisation, made with OAuth. Its kind says which. |
| AI assistant | An AI system (an MCP client) connected to an MCP server: to the portal's `/mcp` by a member, or to the app's local server on the same computer. |
| AI service | The language model provider (Claude, OpenAI, Gemini, a local model and others) that the app or the portal calls for translation and other AI features, with the church's own key. |
| Library | The songs, Bibles and media files of an installation or an organisation. |
| Portal operator | Whoever runs a portal installation (for example a church, or cantibeam.com for portal.cantibeam.com). |
| Data key, master key | The per-organisation AES-256 key that encrypts its files on the portal, and the installation key that wraps every data key. |

## 2. Architectural goals and constraints

| Goal or constraint | Consequence for the architecture |
| --- | --- |
| Nothing may go wrong during a live service | The app works fully offline; network features (remote, MCP, portal sync) run beside it and can fail without touching projection; work that can block runs off the UI thread; unhandled errors are logged and shown, not fatal; crash recovery copies of the schedule and the open song; a pre-service check. |
| Easy to install and use, also without IT staff | The app is one self-contained executable (plus VLC on Windows), with no Java or .NET runtime; settings have safe defaults; QR codes and copy buttons instead of configuration. The portal is one process, one container image, SQLite in a single data directory by default; no message broker, cache or search server. |
| Windows, Linux and macOS | Avalonia UI; platform features (DPAPI, PowerPoint through COM) have a fallback (base64 in a private folder, LibreOffice). The macOS build is new and less tested, and not notarised. |
| Moving from Quelea | Quelea's HSQLDB files, song XML, themes and schedules are read directly, without Java; lyrics use the same plain-text format. |
| Portal also runs on Azure or with a database server | MySQL and SQL Server are supported through EF Core; settings can all be overridden with environment variables. |
| Strict separation of organisations | Every organisation-owned entity has a global query filter; the organisation always comes from the signed-in user or the app token, never from the request. |
| Minimal data, data stays the church's | No telemetry or update checks in the app; no tracking or external resources on the portal; retention periods; immediate account deletion; encrypted files; secrets protected with DPAPI on Windows. |
| Accessible (WCAG 2.1 AA on the portal) for blind and visually impaired users | Automation names on every control of the app and an unvirtualised schedule list; server-rendered semantic HTML with labels, live regions and focus management on the portal; high contrast. |
| Multilingual (en, nl, de, fr, es) | English text is the translation key in both applications; tests fail on any untranslated text. |
| One model for both applications | `Cantibeam.Core` (songs, lyrics, schedule items and file format) and `Cantibeam.Ai` are shared; the portal stores schedule items in the app's own format. |
| Open source, .NET 10 | Avalonia, ASP.NET Core with Blazor, EF Core, ASP.NET Core Identity; no closed components (the NDI runtime and PowerPoint are optional and found at run time). |
| Testability, coverage above 90 % | MVVM with view models that need no window or browser; headless Avalonia tests; services without UI dependencies; an in-memory portal test host for end-to-end tests. |

## 3. Use case view (the "+1": scenarios)

The scenarios below drive and validate the other four views. Each one names the elements it touches, so it can be
traced through them. A1 to A7 are about the desktop app, S1 to S8 about the portal.

```mermaid
flowchart LR
    Operator((Operator)) --> Prepare[Prepare a schedule]
    Operator --> Run[Run the live service]
    Operator --> Import[Import from Quelea and other programs]
    Operator --> AiApp[Translate, detect sections, read songs with AI]
    Musician((Musician)) --> Stage[Stage view, phone stage page]
    Audience((Congregation)) --> Lyrics[Projector, lyrics page on phones]
    Helper((Helper with a phone)) --> Remote[Remote control]
    LocalAi((Local AI assistant)) --> LocalMcp[Read the library, write schedules]
    Visitor((Visitor)) --> Register[Register an organisation]
    Owner((Owner)) --> Invite[Invite members]
    Owner --> Manage[Manage organisation, retention, AI key]
    Owner --> Delete[Delete or restore the organisation]
    Owner --> Assist[Turn AI assistants on or off]
    Member((Member)) --> Plan[Plan a schedule]
    Member --> Songs[Edit and translate songs]
    Member --> Notes[Write notes]
    Member --> Stats[Download song statistics]
    Member --> Link[Link a Cantibeam app]
    Member --> Connect[Connect an AI assistant]
    Assistant((Portal AI assistant)) --> PlanAi[Read the library, create and add to schedules]
    App((Cantibeam app)) --> Sync[Sync libraries and statistics]
    App --> Today[Get today's Final schedule]
    Job((Retention job)) --> Clean[Remove expired data]
```

### A1 Start the app

`Program.Main` claims the single instance (`SingleInstance`: a named mutex and pipe per data folder; a second start
hands its arguments to the first and exits). `AppServices.StartAsync` applies a pending library restore, loads
`settings.json` (`SettingsStore`, migrated to the current version), opens `cantibeam.db` (`SongRepository`), loads
the Bibles in parallel (`BibleLibrary`) and the themes. `AppComposition` builds the view models, `ProjectorHost`
opens the projector and stage windows on their screens (`ScreenMatcher`), and leftovers in `recovery/` are offered.
An automatic backup is made 5 seconds later. When the library is empty and Quelea is found, the import is offered.
When the app is linked to a portal, today's Final schedule is offered (S6).

### A2 Prepare a schedule

The operator searches the song library (SQLite FTS5, accent-insensitive, word prefixes), types a Bible reference or
words (`BibleReferenceParser`, `BibleSearch`) and adds items of any kind (`ScheduleItemTypes`). `ScheduleDocument`
keeps the items, an undo history of 100 steps and a recovery copy written a second after each change
(`RecoveryStore`). Saving writes a `.cbschedule` atomically, with the media embedded (`ScheduleFile`). Other sources
of a schedule: a Quelea `.qsch`, a Planning Center plan (`PlanSchedule`), the in-app assistant from an order of
service (`ScheduleAssistant`, A6) or a download from the portal (S6). The pre-service check (`ServiceCheck`, F7)
lists missing files, unplayable video, screens that are not connected and an unsaved schedule.

### A3 Run the live service

Selecting an item builds its slides into Preview (`ScheduleItem.BuildSlides`). Going live hands them to
`LiveController`, which owns black, hide content, the logo, Clear live with undo, the image-group slideshow timer, and
the playback of video, audio and video backgrounds (`MediaPlayback`, LibVLC). `SlideView` draws every output, the
projector, the stage view, the NDI picture and the thumbnails, from the same slide and theme, fitting the text and
cross-fading. Keys from the keyboard or a presentation clicker step through the slides, and while a presentation is
live the clicker's keys work from every window of the app, whatever has the focus; Shift plus a section key
jumps (`SectionJump`). Notices scroll over the live picture (`NoticeBoard`, `NoticeOverlay`). When a song goes live
its use is logged for CCLI reporting (`song_usage`).

### A4 Phones: lyrics, stage view and remote

When the operator turns the network pages on, `NetworkServers` starts `RemoteServer` (Kestrel) on two ports. The
lyrics and phone stage pages on port 1111 are read-only and open to the local network. The remote on port 1113
uses HTTPS with a self-signed certificate (`RemoteCertificate`), a password checked against a PBKDF2 hash, a session
cookie, a custom header against cross-site requests and a lockout. Pages long-poll `/api/state`, which wakes them
when the state published every 250 ms changes. Remote commands (next, previous, black, hide, logo, clear, slide,
item) are run on the UI thread. The status bar shows the addresses as QR codes.

### A5 Import from Quelea and other programs

`QueleaInstallation.Discover` finds Quelea's data. `HsqlDatabase` rebuilds the HSQLDB tables from the `.script`,
`.log` and `.lobs` files without Java; `JavaSerializedMap` reads translations without creating objects;
`QueleaImporter` brings songs, themes, Bibles, media and settings, and updates instead of duplicating on a second
run. `Import.Songs` reads OpenLyrics, OpenLP, OpenSong, EasyWorship 2007 to 7, ProPresenter 4 to 6, VideoPsalm, ZionWorx,
ChordPro, SongSelect, SongBeamer, Quelea song packs, plain text and the Planning Center API. Every source keeps a stable id, so imports can
be repeated. All input goes through `SafeXml` and `SafeArchive`.

### A6 AI in the app

With a provider and key set in Options (`AiConfig`, key protected by `ApiKeyProtector`), `Cantibeam.Ai` translates
lyrics (`LyricsTranslator`), finds section boundaries without changing a word (`SectionDetector`) and reads songs
from photos or PDF pages (`SongReader`). `ScheduleAssistant` (in `Cantibeam.Mcp`) turns an order of service
(`.docx` or text) into an unsaved schedule with a report, using the library lookups as tools; it cannot add songs,
write files or add media. Every result is shown to the operator before it is used.

### A7 A local AI assistant through the app's MCP server

The operator turns on AI assistants in Options. `McpServerHost` serves MCP (streamable HTTP, stateless) on
`http://localhost:1112/mcp`, loopback only, behind a generated bearer token, and Options gives ready-made settings for
Claude Code, Codex and OpenCode. The tools in `CantibeamTools` search and read songs, add songs, list Bibles and
themes, read passages, report the song usage of a period, read a Word document and write a `.cbschedule`
(`ScheduleBuilder`). They work on the app's live library (`CantibeamLibrary`), so added songs show at once.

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
(optimistic concurrency), so a save based on an older version is refused. Media are uploaded by the page's
script as plain HTTP requests (`Uploads`, `/upload/schedule/{id}`), not over the circuit, and streamed through
`OrganisationFiles` into encrypted files; the page shows progress and stays usable. A member marks the schedule
Final when it is ready.

### S4 Link a desktop app

In the app (Tools > Portal), `PortalLinker` starts a listener on `127.0.0.1:<random port>`, then opens the browser
on `/oauth/authorize` with a PKCE S256 challenge and a random `state`. The member signs in and approves
(`Consent.razor`, `AppLinkService.CreateCodeAsync`). The browser is redirected to the loopback listener with a
one-time code, which the app exchanges at `/oauth/token` for an access token (1 hour) and a refresh token
(90 days, rotated at every use). The refresh token is stored with DPAPI in the app's settings.

### S4a Connect an AI assistant to the portal

An owner turns AI assistants on (`OrganisationService.SetMcpEnabledAsync`). A member adds the portal's `/mcp`
address as a connector in an AI system. The first call has no token, so `McpAuthentication` answers 401 with
`WWW-Authenticate: Bearer resource_metadata=...`. The AI system reads the protected resource metadata (RFC 9728)
and the authorization server metadata (RFC 8414), registers itself at `/oauth/register` (RFC 7591, a public client
with its redirect addresses) and opens `/oauth/authorize` with PKCE S256. The consent page shows the client's name
and where the browser goes back to; on approval the member's code is exchanged at `/oauth/token` as for the
desktop app. The link has the kind `Assistant`. Its tools (`PortalMcpTools`, through `AssistantPlanner`) run as the
member: search and read songs, list Bibles and media, read the song statistics, list and read schedules, create
schedules, change their date, title and status, add items (song, Bible passage, text, countdown) and move them.
There are no delete tools, and
every edit keeps all existing items: it takes the schedule's edit lock, inserts or moves, checks that no item went
missing and saves with the version. Turning assistants off deletes their links; the switch is also checked on
every call.

### S4b Link the mobile app

On the phone, the member enters the portal's address. `MobileLinker` opens the phone's browser sheet on
`/oauth/authorize` with the fixed client id `cantibeam-mobile`, the redirect address `cantibeam://link`, a PKCE S256
challenge and a random `state`. The member signs in and approves (`Consent.razor`); the browser goes to
`cantibeam://link`, which the phone hands back to the app, and the code is exchanged at `/oauth/token` as for the
desktop app. The link has the kind `Mobile`; every member may make one. The refresh token is kept in the phone's
protected storage (Keystore, Keychain). The app then uses the member API (`/api/v1/member/*`, `MemberPlanner`),
which accepts tokens of mobile links only and runs every call as the member: read the overview, schedules, songs,
notes and statistics; create schedules, change date, title and status, add, move and remove items, give tasks and
write notes. An edit takes the schedule's edit lock for the length of the call and is refused while someone edits
the schedule on the portal, so the app never holds a schedule and never overwrites an open editor.

Cantibeam is one of the apps files can be shared with on the phone, one or several at a time (Android:
`ShareActivity`, for pictures, video, sound and documents; iOS: *Open in Cantibeam*, through the document types in
`Info.plist`). The phone reads the files, at most 20 and 100 MB together, and the app opens its *Share with
Cantibeam* page (`Share.razor`), behind the app lock like every page. There the member chooses a coming schedule,
and each file is uploaded and added as its last item (`POST /api/v1/member/schedules/{id}/files`, only the kinds of
file Cantibeam can show), or a chat, and each file is encrypted on the phone and sent as any other chat file, with
a message the member may write along with the first.

The member can put a lock on the app (`AppLock`): a PIN code of 4 to 8 digits, kept as a salted PBKDF2 hash in the
phone's protected storage, and after that the phone's fingerprint or face (Android 11 and later, iOS). The app starts
locked and locks again when it comes back after being out of sight for the time the member chose (at once, or 1, 2, 5
or 10 minutes); while locked the layout draws only the lock, so no page loads. Wrong codes are slowed down after
five. The lock keeps the pages from someone who holds the phone; it does not encrypt what the app stores, and
signing out removes it.

### S4c Chat

Members write each other in the portal (`/chat`) and in the mobile app, one to one or in groups; a group can be made
for a service and then disappears with its schedule. Messages and files are encrypted on the member's device
(`ChatCrypto` in the app, `wwwroot/js/chat/crypto.js` in the browser; both read each other's output, which a shared
set of test vectors checks). The member's private key is opened with a chat password the portal never gets;
`ChatService` only stores public keys, wrapped keys, ciphertext and who is in which chat. The chat page is drawn by
a script, not by Blazor Server, so decrypted text does not pass the server. Devices poll for news. A member can block another
member and report a member or a message; reports (`ChatSafety`) go to the organisation's owners, on the
Organisation page and by mail. The design, its
routes and its limits are in `docs/portal/design.md`.

### S5 Sync

Every 10 minutes and at start, `PortalSync` runs `SyncEngine`: songs and usage records are exchanged through
cursors (`/api/v1/sync/songs`, `/api/v1/sync/usage`); Bible and media files are compared with the hashes known
at the last sync, so additions, changes and deletions on either side are carried over, and a file changed on both
sides goes to the newer one. The engine saves its state (`portal-sync.json`) after each step, so an interrupted sync
continues where it stopped. The portal side is `SyncService`, reached through `SyncApiEndpoints`, which
authenticates the bearer token on every call. Schedules are not synced: they are downloaded (S6) or sent as a draft
on request. A downloaded schedule is remembered with its version (`PortalScheduleLink` in the settings); *File > Save
schedule to the portal* puts the app's items over it (`PUT /api/v1/schedules/{id}/package?version`), refused with 409
when it changed on the portal in the meantime or is locked by an editor there.

### S6 Today's schedule at start

When the app starts, it lists today's schedules (`/api/v1/schedules`, Final only), offers the schedule and
downloads it as a `.cbschedule` package (`/api/v1/schedules/{id}/package`) into the download folder.

### S7 Remove a member, delete an organisation

An owner removes a member: the account, its notes, sessions and app links are deleted at once; open pages lose
access within a minute (`RevalidatingStateProvider`), API calls at once (`AppLinkService.AuthenticateAsync`). An
owner deletes the organisation: it is marked, can be restored for 14 days, and is then removed with every account,
record and file by the `RetentionJob`.

### S8 Retention

Every hour the `RetentionJob` removes schedules (with their notes, files and chat groups) `RetentionDays` after their date,
files shared in a chat after `ChatFileDays`,
reports from the chat 90 days after they were handled and after a year at the latest,
organisations past their restore period, unconfirmed registrations, expired codes and tokens, tombstones older
than 90 days, activity log entries older than a year, and registered AI clients that no link used for 90 days.

## 4. Logical view

The logical view shows the functional elements and their responsibilities, independent of how they are packaged.

### 4.1 System overview

```mermaid
flowchart LR
    subgraph Desktop["Cantibeam desktop app (one per church computer)"]
        Ui[Main window, projector and stage windows]
        Live[Live engine: slides, themes, media]
        Lib[(Local library: songs, Bibles, media, settings)]
        Net[Network servers: lyrics page, remote, MCP]
        Client[Portal client: linking and sync]
    end
    subgraph Shared["Shared libraries"]
        Core[Cantibeam.Core]
        AiLib[Cantibeam.Ai]
        Contracts[Cantibeam.Sync contracts]
    end
    subgraph Portal["Cantibeam Portal (optional, one per church or shared)"]
        Web[Blazor pages, OAuth, sync API, MCP]
        Svc[Business services]
        Store[(Database and encrypted files)]
    end
    Ui --> Live --> Lib
    Net --> Live
    Client --> Lib
    Client -- HTTPS, OAuth --> Web
    Web --> Svc --> Store
    Desktop --> Core
    Desktop --> AiLib
    Client --> Contracts
    Svc --> Core
    Svc --> AiLib
    Web --> Contracts
```

The two applications share no state at run time; they exchange songs, usage records, files and schedule packages
through the sync API, in the schedule file format both understand.

### 4.2 Desktop app

```mermaid
flowchart TB
    subgraph Views["Views (Avalonia XAML)"]
        Main[MainWindow and dialogs]
        Proj[ProjectorWindow: projector and stage]
        Slide[SlideView, NoticeOverlay]
    end
    subgraph VMs["View models and app services"]
        MainVm[MainWindowViewModel]
        Doc[ScheduleDocument]
        LiveC[LiveController, StageDisplay]
        Netw[NetworkServers]
        AiW[AiWorkflows]
        PortalC[PortalConnection]
        Probs[ProblemList]
    end
    subgraph Infra["App infrastructure"]
        Media[MediaPlayback: LibVLC]
        Pres[PresentationRenderer: PDFium, PowerPoint, LibreOffice]
        Ndi[NdiOutput]
        Remote[RemoteServer: Kestrel]
        McpHost[McpServerHost]
        Host[ProjectorHost, SingleInstance, ErrorHandling]
    end
    subgraph CoreL["Cantibeam.Core"]
        Songs[Songs, lyrics, chords]
        Sched[Schedule items, slides, schedule file]
        Bible[Bibles: loader, references, search]
        Themes[Themes]
        Storage[SongRepository, SettingsStore, backups, recovery]
        Sec[ApiKeyProtector, SafeXml, SafeArchive]
    end
    Imp[Import.Quelea, Import.Songs]
    AiL[Cantibeam.Ai]
    SyncC[Cantibeam.Sync client]
    Main --> MainVm
    Proj --> Slide
    MainVm --> Doc & LiveC & Netw & AiW & PortalC & Probs
    LiveC --> Media & Ndi
    Netw --> Remote & McpHost
    AiW --> AiL
    PortalC --> SyncC
    MainVm --> Imp
    VMs --> CoreL
    Pres --> Storage
```

### 4.3 Portal

```mermaid
flowchart TB
    subgraph Presentation
        Pages[Blazor pages and account pages]
        PVMs[View models]
        Api[Sync API, OAuth endpoints and metadata, downloads and uploads]
        Mcp[MCP server: PortalMcpTools, McpAuthentication]
    end
    subgraph Business["Business services"]
        Org[OrganisationService]
        Mem[MemberService]
        Conf[EmailConfirmationService]
        Sch[ScheduleService]
        Note[NoteService]
        Song[SongLibraryService]
        PLib[LibraryService]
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
    subgraph SharedP["Shared with the desktop app"]
        CoreP[Cantibeam.Core: songs, lyrics, schedule items and file format]
        ContractsP[Cantibeam.Sync contracts]
    end
    Pages --> PVMs --> Business
    Api --> Business
    Mcp --> Business
    Business --> Infrastructure
    Business --> CoreP
    Api --> ContractsP
    Files --> Keys
```

### 4.4 Domain model (shared)

```mermaid
classDiagram
    class Song {
        Title, Author, Ccli, Copyright, Key
        Lyrics, Sequence, Translations
        ThemeName, SyncId, Modified
    }
    class ScheduleItem {
        <<abstract>>
        Title, ThemeName, Files
        BuildSlides(SlideOptions)
    }
    class Slide {
        Lines, ChordLines, TranslationLines
        SideBySide, FooterLines
        Image, Video, Audio, Countdown
    }
    class Theme {
        Fonts, colours, background
        Shadow, position, alignment
    }
    ScheduleItem <|-- SongItem
    ScheduleItem <|-- BiblePassageItem
    ScheduleItem <|-- ImageItem
    ScheduleItem <|-- ImageGroupItem
    ScheduleItem <|-- VideoItem
    ScheduleItem <|-- AudioItem
    ScheduleItem <|-- PresentationItem
    ScheduleItem <|-- TextItem
    ScheduleItem <|-- CountdownItem
    SongItem --> Song
    ScheduleItem ..> Slide : builds
    Slide ..> Theme : drawn with
```

| Element | Holds | Notes |
| --- | --- | --- |
| `Song` | Title, author, CCLI, copyright, key, capo, lyrics in Quelea's plain-text format (sections, titles, chord lines), sequence, translations per language, theme, sync id | Parsed by `LyricsParser`; chords by `InlineChords` and `ChordTransposer`. |
| `ScheduleItem` | One kind per class, registered once in `ScheduleItemTypes` with its file-format id and file extensions | The single list both applications use; the portal stores items as this JSON. |
| `Slide`, `SlideOptions` | What one screen shows, and how items are split (lines per slide, verses, footer, CCLI number) | Built by the item, drawn by `SlideView`. |
| `Theme` | Fonts, colours, background (colour, picture or video), shadow, position, uppercase, margin | Chosen by `ThemeResolver` from the item, the song or the default; read from Quelea by `QueleaThemeFormat`. |
| Bible | Books, chapters and verses from Zefania, the short b/c/v form or OSIS | Loaded by `BibleLoader` (no DTDs, at most 64 MB), kept in memory by `BibleLibrary`. |
| `.cbschedule` | A zip with `schedule.json` (version 1) and media under `media/<guid><ext>` | Saved atomically; embedded media are extracted under content-hash names, never under names from the archive. |

### 4.5 Portal data model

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
    Organisation ||--o{ ChatConversation : has
    PortalSchedule |o--o{ ChatConversation : "group for"
    ChatConversation ||--o{ ChatMember : has
    ChatConversation ||--o{ ChatKey : "per member and version"
    ChatConversation ||--o{ ChatMessage : holds
    ChatConversation ||--o{ ChatFile : shares
    PortalUser ||--o| ChatIdentity : has
    PortalUser ||--o| ProfilePhoto : has
    Organisation ||--o| OrganisationLogo : has
    PortalUser ||--o{ ChatBlock : blocks
    Organisation ||--o{ ChatReport : has
```

| Entity | Holds | Notes |
| --- | --- | --- |
| `Organisation` | Name, language, retention days, wrapped data key, AI settings (key encrypted with the data key), AI assistants switch, change counter, deletion request, blocked since | The unit of separation. While blocked by the administrator or waiting for deletion, members, linked apps and shared links are refused. |
| `PortalUser` | Identity account plus display name, language override, owner and "may link apps" flags | Belongs to exactly one organisation. |
| `Invitation` | Address, token hash, expiry (7 days) | |
| `PortalSchedule` | Date, title, status, items as schedule-format JSON, version, lock holder and expiry | Media items refer to `portal-file:<id>`. |
| `Note` | Author, recipient, optional schedule, text (at most 4000 characters), read time | |
| `ChatIdentity` | A member's public key, and the private key encrypted under the chat password (salt, iterations), version | The portal cannot open the private key. |
| `ChatConversation`, `ChatMember` | Kind (group or direct), name, optional schedule, key version, "needs a new key" flag, last sequence number; per member: admin flag, last read | A direct chat exists once for each pair; a group for a schedule is deleted with it. |
| `ChatKey` | The chat's key for one member in one version, as an envelope only that member can open | |
| `ChatMessage`, `ChatFile` | Sequence number, sender, time, key version, ciphertext; a file's size and uploader | Lines of the portal itself (made, added, left) are plain. |
| `ProfilePhoto`, `OrganisationLogo` | A small picture with its type and version | At most 300 kB. |
| `LibrarySong` | The song (title, author, CCLI, lyrics, translations), modification time, change version, deleted flag | Keyed by (organisation, id) so restored libraries keep their ids. |
| `LibraryFile` | Kind (Bible or media), name, size, SHA-256, modification time, change version, deleted flag | Content in a `StoredFile`. |
| `SongUseRecord` | Song title, author, CCLI, copyright, time used, sending app link | Keyed by (organisation, device-made id), so a resend is harmless. |
| `StoredFile` | File name, content type, size, hash | Content encrypted on disk. |
| `AppLink`, `AppToken`, `AuthorisationCode` | Kind (desktop app or AI assistant), device or assistant name, client id, user, last seen; token and code hashes with expiry | Deleting a link deletes its tokens. Codes and refresh tokens only work for the client they were issued to. |
| `OAuthClient` | Client id, name, registered redirect addresses, last use | AI systems that registered themselves; not tied to an organisation until a member approves one. Removed after 90 days unused. |
| `AuditEntry` | Time, actor (id and name at the time), action, subject (an address, device or schedule) | The activity log owners see; kept for a year. |
| `Administrator` | E-mail address, Argon2id password hash, authenticator secret (encrypted with the master key), set-up link hash and expiry, failed attempts and lock-out, last accepted code step, session stamp | Not tied to an organisation and not a `PortalUser`: the one account of the person who runs the portal, for `/admin` only. Its address comes from `Portal:AdminEmail`; a row with another address is removed at start. |
| `JobLease` | Job name, holding instance, expiry | Not tied to an organisation. Lets one instance at a time run the retention job. |
| `MailCount` | Kind (account mail or registration), SHA-256 of the address, time | Not tied to an organisation. Makes the mail limits hold across instances; kept a day. |

### 4.6 Responsibilities

**Desktop app**

| Element | Responsibility |
| --- | --- |
| Views (`Views/`, `Controls/`) | Markup and drawing only; bind to view models (compiled bindings). |
| `AppComposition` | Builds the view models and app services with Microsoft.Extensions.DependencyInjection, validated at start. |
| `MainWindowViewModel` | The main window: library, Bible and media tabs, preview, commands; delegates to the services below. |
| `ScheduleDocument` | The open schedule: items, open and save, undo and redo, recovery copy. |
| `LiveController`, `StageDisplay` | What is live: slides, black, hide, logo, clear with undo, slideshow, media; the stage view's clock, timers and message. |
| `ProjectorHost`, `ScreenMatcher`, `NdiSource` | Projector, stage and output 2 windows on the chosen screens, found again by name and resolution when screens change. Each can be an NDI source instead of a screen; `NdiSource.For` derives the wanted sources from the settings. |
| `SlideView` | Draws a slide with its theme: text fitting, chords, translations, two Bibles side by side, footer, countdown, video frames, fades. |
| `MediaPlayback` | Video and audio through LibVLC, frames into memory so they can be drawn under text and fades. |
| `PresentationRenderer` | PDF pages through PDFium; PowerPoint and Impress files converted to PDF first; pages cached. |
| `PresentationBuilds` | Splits PowerPoint slides that change on a click into a slide per click, in the .pptx file itself and before the conversion, so it works with PowerPoint and LibreOffice alike. Older formats are first saved as .pptx; a file that cannot be split is converted whole. |
| `NdiOutput` | One per NDI source: renders the picture of the projector, the stage view or output 2 off screen and sends it through the newest installed NDI runtime (NDI 2 to 6). |
| `WebPageView`, `LocalPage` | A web page over the projector picture in the system's browser (WebView2, WKWebView, WebKitGTK), without stored cookies; YouTube through a page served on loopback, because the player needs a referrer. |
| `MusicPlayer` | Background music lists on a `MediaPlayback` of their own; waits while the schedule plays sound. |
| `SignalSender` | Sends named MIDI, OSC and HTTP messages from this computer's settings; schedules hold names only. |
| `SheetMusicCutter` | Trims sheet music and cuts it between the staves into wide slides. |
| `QuestionBoard` | Takes questions from phones with limits per address; the operator decides what is shown. |
| `VlcServiceRecorder` | Records a sound input as MP3 through a LibVLC output chain. |
| `ApiBibleClient` | Fetches passages from API.Bible with the church's own key; text is refreshed after 30 days. |
| `NetworkServers`, `RemoteServer`, `RemoteCertificate` | The lyrics, phone stage and remote pages; starting and stopping them when settings change. |
| `McpServerHost`, `CantibeamTools`, `ScheduleBuilder` | The local MCP server for AI assistants on the same computer. |
| `AiWorkflows` | The app's AI features, on `Cantibeam.Ai`, with results shown before they are used. |
| `PortalConnection` | Linking, the background sync, today's schedule and sending a schedule as a draft, on `Cantibeam.Sync`. |
| `ProblemList`, `ServiceCheck` | Problems in the status bar and on items; the pre-service check. |
| `SongRepository` | Songs, themes, usage log and tombstones in SQLite with full-text search. |
| `SettingsStore`, `AppPaths` | Settings with versioned migration and atomic save; the data folder (default, `CANTIBEAM_HOME` or portable). |
| `LibraryBackup`, `AutomaticBackup`, `LibraryRestore`, `RecoveryStore` | Backups without secrets, restore at the next start, crash recovery. |
| `ErrorLog`, `ErrorHandling` | Daily log files kept 30 days; unexpected errors logged and shown in the status line instead of closing the app. |
| `Loc` | Translates the UI from `Languages/<lang>.json`, also texts in XAML and automation names. |

**Portal**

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
| `AssistantPlanner` | What an AI assistant may do, as its member: read the library, the song statistics and schedules, create schedules, change date, title and status, add and move items. Never removes anything. |
| `PortalMcpTools`, `McpAuthentication` | The MCP server's tools (ModelContextProtocol.AspNetCore, stateless HTTP) and the bearer check in front of `/mcp`, which accepts assistant tokens only. |
| `OAuthMetadata` | Protected resource and authorization server metadata, and dynamic client registration. |
| `SyncService` | The sync API's logic: song and usage cursors, file manifests, uploads, downloads, schedules for apps. |
| `AuditLog` | The activity log: records sign-ins, lockouts, account, member, app link and settings changes and deleted schedules, in the same save as the action; lists them for owners. |
| `AdministratorAccounts` | The administrator's account: made (and mailed a set-up link) or removed at start to match `Portal:AdminEmail`; set-up of password and authenticator app through the mailed link, which is also the recovery path; sign-in with address, password and TOTP code, locked for 15 minutes after five wrong attempts; a session stamp that signing out or a new set-up changes. |
| `PortalAdministration` | What the administrator can do, each call checked against the configured address: list, rename, block and delete organisations (deletion uses the owners' 14-day restore period), read an organisation's activity log, give an account another e-mail address, mail a password link, remove two-step verification, lift a lock-out, and list e-mail addresses. Changes are added to the organisation's own activity log with the actor "Portal administrator". It has no call that reads schedules, songs or files. |
| `AdminAccess`, `AdminGate` | The administrator's own cookie scheme (path `/admin`, SameSite strict, one hour idle), validated on every request against the account's stamp, and the middleware in front of `/admin`: 404 without `Portal:AdminEmail` or on another host than `Portal:AdminHost`, and only the sign-in and set-up pages open without a session. A member's cookie counts for nothing there, nor the administrator's elsewhere. |
| `Totp` | RFC 6238 codes for the administrator's sign-in (members use ASP.NET Core Identity's). |
| `MailThrottle` | At most three account mails per address a day and `MaxRegistrationsPerHour` registrations an hour, counted in the database (`MailCount`) for all instances together. |
| `RetentionJob`, `JobLeases` | Hourly clean-up (S8), run by the instance that holds the job's lease in the database. |
| `Uploads`, `FileUpload` | File uploads from the pages as streamed HTTP requests with the page's antiforgery token, with progress in the page. |
| `PortalDb` | Creates short-lived contexts for one organisation and checks that a user is (still) a member or owner. |
| `KeyRing` | Master key, data keys, encryption of small secrets. |
| `EncryptedFileStore` | Streams files into and out of AES-256-GCM chunked files. |
| `MailSender` | SMTP through MailKit, or `.eml` files when no server is set. |

## 5. Process view

The process view shows what runs concurrently and how requests flow.

### 5.1 Desktop app: processes and threads

The app is **one operating system process** per data folder (a second start hands over to the first), with:

- **The Avalonia UI thread**: view models, rendering of every window and `DispatcherTimer`s (remote state 250 ms,
  countdowns 250 ms, stage clock, slideshow, NDI frames at 30 fps per source while the picture moves, once a second when it stands still,
  4 times a second for the stage view).
- **Thread-pool work** for everything that can block: SQLite (behind one write semaphore), loading and searching
  Bibles, decoding pictures, rendering presentation pages (behind one PDFium lock), the automatic backup, the
  single-instance pipe listener.
- **LibVLC's own threads** for decoding; start and stop calls go through one serial queue, off the UI thread.
- **A dedicated STA thread** for PowerPoint through COM, or an external `soffice` process (LibreOffice) with a
  3-minute time-out.
- **In-process Kestrel hosts** for the lyrics and remote pages and for the MCP server. Their commands are marshalled
  to the UI thread with `Dispatcher.UIThread.InvokeAsync`.
- **The portal sync loop** (`PortalSync`, a `PeriodicTimer` of 10 minutes on a thread-pool thread), which never
  overlaps itself, never throws and is awaited when the app closes.

### 5.2 Portal: processes and threads

The portal is **one operating system process** (Kestrel), with:

- **HTTP requests**: account pages (static server rendering), the OAuth endpoints, the sync API, the MCP server
  (stateless: every request carries its token), downloads, and uploads from the pages (streamed request bodies).
  Each request gets a DI scope.
- **Blazor Server circuits**: one per open interactive page, over a WebSocket (SignalR). A circuit keeps its view
  models in memory as long as the page is open. Services open a new `PortalDbContext` per operation, so a long-lived
  circuit never holds a database context.
- **Hosted service** `RetentionJob`: starts 30 seconds after start-up, then runs every hour.
- **Timers inside circuits**: the schedule editor renews its lock every 30 seconds; the authentication state is
  revalidated every minute.

### 5.3 Concurrency control

| Situation | Mechanism |
| --- | --- |
| Cantibeam started twice on one data folder | Named mutex and pipe per data folder: the second start hands its arguments to the first and exits. |
| A background task and the UI change the library | One write semaphore in `SongRepository`; SQLite in WAL mode with a busy time-out. |
| Commands from the remote or an MCP client during a service | Marshalled to the UI thread, so they are serialised with the operator's own actions. |
| The app closes during a sync | `PortalConnection` waits for `PortalSync.StopAsync`; the engine's state is saved after each step. |
| Two people edit one portal schedule | Lock in the database (holder and expiry), checked on every save and status change. An AI assistant takes the same lock for each change and is refused while anyone, its own member included, edits the schedule. |
| A stale editor saves | The schedule's `Version` is a concurrency token: the save is refused. |
| Two apps sync at once | Each organisation has a `ChangeCounter` concurrency token; `PortalDb.RetryOnConflictAsync` retries up to five times, so change versions stay unique and ordered. |
| A refresh token is replayed | The token is marked used at the first exchange; a second use revokes the whole link. One exception keeps a lost answer from unlinking a device: the token used last, sent again between 10 seconds and 1 hour later while the refresh token issued for it was never used, withdraws that unused token and gets a new pair. |
| Several portal instances start at once | The master key file is created with `FileMode.CreateNew`; migrations run before requests are served. |
| Several instances run the clean-up | A lease row (`JobLease`) is taken with one conditional update; only its holder runs the job, about once an hour for all instances. |
| Several instances send account mail | Each attempt is stored before the window is counted (`MailCount`), so instances acting at the same moment never pass a limit together. |

### 5.4 Flows

Going live in the app:

```mermaid
sequenceDiagram
    participant O as Operator
    participant M as MainWindowViewModel
    participant L as LiveController
    participant V as SlideView (projector, stage, NDI)
    participant P as Phones (lyrics, stage, remote)
    O->>M: select item
    M->>M: BuildSlides into Preview
    O->>M: F5
    M->>L: Show(item, slides, theme)
    L->>V: slide, theme, media frames
    L-->>M: live state changed
    M-->>P: state published (250 ms), long poll answered
    P->>M: remote command (next, black)
    M->>L: on the UI thread
```

Signing in to the portal:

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

Linking the app and syncing:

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

Connecting an AI assistant to the portal:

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

### 5.5 Error handling

**App.** Unhandled exceptions on the UI thread are caught by `ErrorHandling`, written to the day's log
(`logs/cantibeam-yyyy-MM-dd.log`) and shown in the status line; the service goes on. Problems with items (a missing
file, a presentation that cannot be opened, video that cannot play) become `Problem`s on the item and in the status
bar instead of errors. A damaged `settings.json` is kept as `.broken` and defaults are used. Sync and network
server failures are reported in their own status and never reach the live engine.

**Portal.** Services throw `PortalException` with a kind (Invalid, NotFound, Forbidden, Conflict) and an English
message that is the translation key. View models show it translated; the sync API maps it to 400, 404, 403 or 409;
downloads to 403 or 404. Unexpected exceptions go to the exception handler page (`/error`) outside development. Mail
delivery failures are logged and do not break the flow that sent the mail.

## 6. Development view

### 6.1 Projects and dependencies

```mermaid
flowchart BT
    Core[Cantibeam.Core]
    Ai[Cantibeam.Ai] --> Core
    Quelea[Cantibeam.Import.Quelea] --> Core
    ImpSongs[Cantibeam.Import.Songs] --> Quelea
    Mcp[Cantibeam.Mcp] --> Ai
    Sync[Cantibeam.Sync] --> Core
    App[Cantibeam.App] --> Mcp
    App --> ImpSongs
    App --> Sync
    App --> Ai
    Data[Cantibeam.Portal.Data] --> Sync
    Sqlite[Cantibeam.Portal.Data.Sqlite] --> Data
    MySql[Cantibeam.Portal.Data.MySql] --> Data
    SqlServer[Cantibeam.Portal.Data.SqlServer] --> Data
    Services[Cantibeam.Portal.Services] --> Data
    Services --> Ai
    Services --> Sqlite
    Services --> MySql
    Services --> SqlServer
    Web[Cantibeam.Portal] --> Services
    MobileUi[Cantibeam.Mobile.Ui] --> Sync
    Mobile[Cantibeam.Mobile] --> MobileUi
```

| Layer | Project | May use | Must not use |
| --- | --- | --- | --- |
| Shared domain | `Cantibeam.Core` (songs, lyrics, Bibles, schedules, themes, storage, settings, security), `Cantibeam.Ai` | .NET, SQLite, DPAPI; the Anthropic SDK in `Ai` only | UI, portal or app projects |
| Importers | `Cantibeam.Import.Quelea`, `Cantibeam.Import.Songs` | Core | UI |
| App libraries | `Cantibeam.Mcp` (local MCP server, schedule assistant), `Cantibeam.Sync` (contracts and client) | Core, Ai | Portal projects (the app ships them) |
| App | `Cantibeam.App` (Avalonia, LibVLC, PDFium, Kestrel) | Everything above | Portal projects |
| Portal data | `Cantibeam.Portal.Data` (+ one migrations project per database) | EF Core, Identity stores, Sync contracts | Services, web |
| Portal business | `Cantibeam.Portal.Services` | Data, Sync contracts, Ai, Core | ASP.NET Core web types (except Identity) |
| Portal presentation | `Cantibeam.Portal` | Everything in the portal | Direct `DbContext` use (always through services) |
| Mobile app | `Cantibeam.Mobile.Ui` (pages, session, translations), `Cantibeam.Mobile` (the .NET MAUI shell for Android and iOS; built with `Cantibeam.Mobile.slnx`) | Sync contracts and client, Core | Portal projects, the desktop app |
| Tests | `tests/Cantibeam.Tests` (libraries), `tests/Cantibeam.App.Tests` (headless app), `tests/Cantibeam.Portal.Tests` | Everything | |

### 6.2 Conventions

- **MVVM** in both applications with CommunityToolkit.Mvvm: views and `.razor` files only bind. App view models are
  tested headless (Avalonia.Headless), portal view models without a browser, portal pages with bUnit and portal
  flows end to end with the ASP.NET Core test host. The app's portal client is tested against the real portal test
  host.
- **One registry of schedule item kinds**: a new kind is one entry in `ScheduleItemTypes`.
- **Organisation scope** (portal): services never take an organisation id from a caller who is a person; they start
  with `PortalDb.OpenForMemberAsync(userId, ownerOnly)`. The sync API gets the organisation from the token.
- **Defensive input handling**: imported files through `SafeXml` and `SafeArchive` with size limits; file names,
  lengths, dates, item counts and sizes checked in the services, not only in the forms; network paths refused for
  MCP and AI-built schedules.
- **Translations**: English text is the key; `TranslationTests` (app) and `PortalTranslationTests` fail on missing,
  unused or mismatched texts.
- **Migrations**: the app's SQLite schema by `PRAGMA user_version`, settings by a version number; the portal's per
  database provider, generated with `dotnet ef`; a test fails on model changes without a migration.
- **Central package management**: versions in `Directory.Packages.props`; shared settings (version, licence,
  nullable) in `Directory.Build.props`.

### 6.3 Build and delivery

| Trigger | Workflow or script | Result |
| --- | --- | --- |
| Push to `main`, `v*` tags, pull requests | `.github/workflows/ci.yml` | Build and all three test suites on Windows and Linux; the Windows installer and the Linux tarball as artifacts |
| Release by hand | `build/build-installer.ps1` (optionally signed by `build/sign.ps1`), `build/publish-linux.sh` | `cantibeam-<version>-win-x64-setup.exe`, `cantibeam-<version>-linux-x64.tar.gz` and `-linux-arm64.tar.gz`, each with a `.sha256` |
| Push to `Development` | `.github/workflows/portal.yml` | Portal tests, image `ghcr.io/dib0/cantibeam-portal:test` |
| Published release | `.github/workflows/portal.yml` | Image `:<version>` and `:latest` |
| By hand | `docs/manual/tools`, `build/docs/build-portal-docs.ps1` | The app's manual in five languages; this document and the portal guides as Word and PDF |

The app is published self-contained as one file per runtime (ReadyToRun, not compressed, for start-up time); on
Windows the trimmed LibVLC files stay beside it. The NSIS installer (`installer/cantibeam.nsi`) installs to
Program Files, adds shortcuts and optionally associates `.cbschedule`. The Linux tarball holds the binary, a
desktop file, the icon and a per-user `install.sh`; it uses the system's VLC.

The portal image is built from `src/Cantibeam.Portal/Dockerfile`: an SDK stage publishes the portal, the runtime
stage (`mcr.microsoft.com/dotnet/aspnet:10.0`) runs it as a non-root user on port 8080 with `/data` as a volume.

## 7. Physical view

### 7.1 In the church

```mermaid
flowchart LR
    subgraph Pc["Church computer"]
        App[Cantibeam app]
        Lib[("Data folder: cantibeam.db, settings.json, bibles/, media/, backups/, logs/")]
        LocalAi[AI assistant on the same computer]
    end
    Projector[Projector]
    StageScr[Stage screen]
    Phones[Phones of the congregation, musicians and helpers]
    NdiRx[OBS, vMix, an NDI monitor or a computer at the projector]
    Portal[Cantibeam Portal]
    AiSvc[AI service chosen by the church]
    Pco[Planning Center]
    App --- Lib
    App -- video output --> Projector
    App -- video output --> StageScr
    Phones -- "HTTP 1111 lyrics and stage, HTTPS 1113 remote" --> App
    App -- NDI --> NdiRx
    LocalAi -- "HTTP on localhost 1112, MCP" --> App
    App -- HTTPS --> Portal
    App -- HTTPS, only on request --> AiSvc
    App -- HTTPS, only on request --> Pco
```

### 7.2 Portal: single host or container (default)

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

### 7.3 Portal: Azure or with a database server

- Azure App Service (Linux container) behind Azure's front end, `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
- `/data` on an Azure Files share (encrypted files, data protection keys).
- Azure SQL (`SqlServer`) or MySQL instead of SQLite; the master key in Key Vault, passed as `Portal__MasterKey`.
- Several instances are possible with a database server: locks, versions, tokens, the retention job's lease and
  the mail counts live in the database; the data protection keys are shared through the data directory. Blazor
  circuits need session affinity (ARR affinity). The rate limits on sign-in, the token endpoint and the API are
  counted per instance; for strict limits, set them in the load balancer as well.

### 7.4 Data at rest

**App.** The data folder is `%APPDATA%\Cantibeam` on Windows and `~/.config/Cantibeam` on Linux (mode 700), or the
folder in `CANTIBEAM_HOME`, or `data` beside the executable when a file named `portable` is there.

| Data | Where | Protection |
| --- | --- | --- |
| Songs, themes, usage log | `cantibeam.db` (SQLite, WAL) | The user's profile folder |
| Settings | `settings.json` | AI keys, the MCP token and the portal refresh token protected by `ApiKeyProtector`: DPAPI for the current user on Windows, only base64 elsewhere (the folder is private); the remote password as a PBKDF2-SHA256 hash (210,000 iterations) |
| Bibles, media, embedded schedule media | `bibles/`, `media/`, `embedded/` | The user's profile folder |
| Remote certificate | `remote-certificate.pfx.protected` | DPAPI on Windows |
| Backups, recovery copies, logs, presentation cache | `backups/`, `recovery/`, `logs/` (30 days), `cache/` (60 days unused) | Backups leave out the AI keys and the MCP token |
| Sync state | `portal-sync.json` | Hashes and cursors only |

**Portal.**

| Data | Where | Protection |
| --- | --- | --- |
| Accounts, organisations, schedules, songs, notes, statistics | Database | Server access control; passwords as Argon2id (19 MiB, 2 iterations); tokens and codes as SHA-256 hashes; AI key encrypted with the organisation's data key |
| Files (media, Bibles, presentations) | `<data>/organisations/<id>/files/*.bin` | AES-256-GCM in 64 KiB chunks, per-file nonce prefix, chunk index and last-chunk flag authenticated |
| Data keys | Database (`Organisation.WrappedDataKey`) | AES-256-GCM with the master key |
| Chat messages, chat keys, members' chat key pairs | Database | Encrypted on the members' devices (AES-256-GCM; P-256 ECDH envelopes; the private key under the member's chat password, PBKDF2-SHA256, 600,000 iterations); the portal holds no key that opens them |
| Files shared in a chat | `<data>/organisations/<id>/files/*.bin` | Encrypted on the device, and with the organisation's file encryption on top |
| Profile photos, the organisation's logo | Database | Server access control; at most 300 kB each |
| Master key | `<data>/keys/master.key` (mode 600) or `Portal__MasterKey` | File system or secret store |
| Cookie keys | `<data>/keys/dataprotection` | ASP.NET Core Data Protection |
| Unsent mail (no SMTP) | `<data>/mail/*.eml` | File system; for test installations only |

### 7.5 Network

| From | To | Protocol | Purpose |
| --- | --- | --- | --- |
| Phones on the local network | App, port 1111 (all interfaces) | HTTP | Lyrics page and phone stage view, read-only; off by default |
| Phones on the local network | App, port 1113 (all interfaces) | HTTPS (self-signed) by default | Remote control with a password; off by default |
| AI assistant on the same computer | App, port 1112 (loopback only) | HTTP, MCP | Local MCP server with a bearer token; off by default |
| App | NDI receivers | NDI (mDNS, TCP, UDP) | Projector picture, and the stage view and output 2 as sources of their own when chosen instead of a screen; off by default |
| App | AI service, Planning Center | HTTPS | Only when the operator uses those features |
| Browser | Portal | HTTPS, WebSocket | Pages and interactive circuits |
| Desktop app | Portal | HTTPS (HTTP allowed on a local network) | OAuth token endpoint, sync API |
| AI assistant | Portal | HTTPS | OAuth metadata, registration and token endpoint, MCP server at `/mcp` |
| Browser | Desktop app | HTTP on 127.0.0.1, random port | OAuth redirect with the code, only during linking |
| Browser | AI system | HTTPS (or HTTP on the computer itself) | OAuth redirect with the code to the address the assistant registered |
| Portal | SMTP server | SMTP with STARTTLS or TLS | Invitations, confirmations, password resets |
| Portal | AI service | HTTPS | Lyrics translation, only when someone asks |

The app makes no other connections: no update check and no telemetry. The portal's pages load nothing from other
origins; the content security policy enforces this. Only the consent page lets its form redirect to one more
origin: that of the assistant's redirect address. The app's web pages have a strict content security policy too;
only the lyrics page loosens it when the operator adds custom HTML.

## 8. Quality attributes

| Attribute | How the architecture provides it |
| --- | --- |
| Reliability during services | Offline by design; blocking work off the UI thread; media and presentations prepared before they go live (cached pages, decoded pictures); errors logged and shown instead of fatal; crash recovery; automatic backups; the pre-service check; screens found again when reconnected; network features isolated from the live engine. |
| Security | App: network features off by default; the MCP server on loopback only with a bearer token compared in constant time; the remote over HTTPS with a hashed password, session cookie, CSRF header and lockout; secrets with DPAPI; safe XML and archive reading; schedule media never extracted under names from the archive; network paths refused for assistants. Portal: organisation filters on every query; membership re-checked on every service call; Argon2id; TOTP and recovery codes; lockout; rate limits on account forms, the token endpoint and the API; antiforgery on forms; strict content security policy, `nosniff`, `frame-ancestors 'none'`, `no-referrer`; PKCE everywhere, loopback redirects for the desktop app and registered redirects for assistants; tokens bound to their client and kind (assistant tokens never reach the sync API, desktop tokens never the MCP server); rotating refresh tokens with replay detection; AI assistants off by default and unable to delete; encrypted files. |
| Privacy | No telemetry or update checks; AI and Planning Center only on request with the church's own key or token (the Planning Center secret is never stored); data minimisation, no tracking or external resources, retention periods and immediate deletion of removed members on the portal, with a privacy statement. |
| Accessibility | App: automation names on controls (translated), screen-reader text for slides, an unvirtualised schedule list, full keyboard control, light and dark themes. Portal: semantic HTML, a skip link, focus moved to the new page's heading after navigation, labels on every field, `role="alert"` and `role="status"` for messages, a native disclosure for the account menu, contrast of at least 7:1 for text. |
| Usability | Four panels (library, schedule, preview, live), keys that match presentation clickers, QR codes for phones, ready-made assistant settings, one-click portal linking, plain language, translated texts, explicit sending of local schedules (never automatic). |
| Maintainability | Layers with one direction of dependency, MVVM in both applications, one registry of item kinds, shared Core, high test coverage. |
| Portability | The app on Windows and Linux (x64, ARM64) as one file, and on macOS (Apple silicon, Intel) as an app bundle; the portal on three databases, as a plain container, with all settings overridable by environment variables. |
| Availability | Portal: health endpoint (`/health`), stateless HTTP API, idempotent sync (cursors, device-made ids), retries on write conflicts. The app keeps working when the portal is down. |
| Performance | App: full-text search, Bibles in memory, pictures downscaled and cached, presentation pages cached, video frames drawn directly, start-up without compression of the executable. Portal: files streamed in 64 KiB chunks, indexed queries per organisation, paged sync. |

## 9. Constraints and known limitations

- **macOS is less tested.** The app is signed ad hoc and not notarised, so the first start needs right-click > Open.
- **Secrets on Linux are only encoded.** Without DPAPI, keys and tokens in `settings.json` rely on the private data
  folder; Options says so.
- **The lyrics page is plain HTTP and open to the local network.** It is read-only and off by default; the remote
  has its own HTTPS port and a password.
- **Optional parts found at run time.** NDI needs the NDI runtime, PowerPoint files need PowerPoint or LibreOffice,
  video on Linux needs the system's VLC.
- **Quelea's CACHED tables cannot be read.** They are stored in HSQLDB's binary `.data` file; the importer warns.
- **Single writer database for SQLite** on the portal. SQLite serialises writes; this suits one church or a small
  shared portal. Larger installations should use a database server.
- **Rate limits are per instance.** With several portal instances, each counts sign-in attempts, token requests
  and API calls on its own; strict limits belong in the load balancer. The mail limits and the clean-up do hold
  for all instances together.
- **Blazor Server needs a live connection.** Interactive portal pages stop working when the WebSocket drops; account
  pages and downloads do not depend on it.
- **Texts in the portal database are not encrypted separately** (only files and the AI key are); they rely on the
  protection of the database server and its backups.
- **Chat is end-to-end encrypted, with limits.** The portal sees who writes whom and when, not what. Messages are
  not signed and there is no forward secrecy; a portal that is taken over could hand out a false public key, which
  members can detect by comparing security codes but which is not prevented. Nothing is pushed: the page and the app ask
  for news while they are open, and for its notifications the app also asks about every 15 minutes while it is
  closed, so a notification can be that late.
- **The master key cannot be changed** (accepted risk). It wraps every organisation's data key; changing it makes
  stored files unreadable. Operators keep a copy of the key apart from the data backup and test restores.
- **Last change wins** for songs edited in two places between two syncs.
- **Portal client registration is open.** Any AI system can register itself; it gets nothing until a member
  approves it, registration is rate limited, and unused clients are removed after 90 days. A member who approves an
  assistant hands it their rights within the limits of the tools, and what it reads goes to that AI system. The same
  holds for an assistant given the app's MCP token.
