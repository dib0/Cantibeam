# Developing the Cantibeam Portal

## Projects

| Project | What it holds |
| --- | --- |
| `Cantibeam.Sync` | The sync API contracts, shared by the portal and the desktop app |
| `Cantibeam.Portal.Data` | Entities and `PortalDbContext` (organisation filters) |
| `Cantibeam.Portal.Data.Sqlite`, `.MySql`, `.SqlServer` | One migrations assembly per database |
| `Cantibeam.Portal.Services` | All business rules; no web code |
| `Cantibeam.Portal` | Blazor pages (views), view models, account pages, OAuth, the sync API and the member API |
| `Cantibeam.Mobile.Ui` | The pages of the mobile app (a Razor class library); they use the member API through `MemberClient` |
| `Cantibeam.Mobile` | The Android and iOS app (.NET MAUI Blazor Hybrid) around those pages; not in `Cantibeam.slnx` |
| `tests/Cantibeam.Portal.Tests` | Service, view model, bUnit page and end-to-end tests |

Pages only bind to view models (`ViewModels/`); view models call the services; services open a short-lived
`PortalDbContext` per call through `PortalDb`, scoped to one organisation.

## Running

```sh
dotnet run --project src/Cantibeam.Portal
```

Without SMTP settings, mail (invitations, address confirmations, password resets) is written to `src/Cantibeam.Portal/data/mail`.

## Tests

```sh
dotnet test --project tests/Cantibeam.Portal.Tests
dotnet test --project tests/Cantibeam.Portal.Tests --coverage --coverage-output-format cobertura
```

`PortalTranslationTests` fails when a text shown to people has no translation in every language: add it to
`src/Cantibeam.Portal.Services/Languages/*.json` (texts the desktop app already translates are read from its files).

## The mobile app

The app for Android and iOS shows a member the overview, the schedules (with the words and chords of the songs),
who does what, the notes, the songs and the song statistics, and lets them plan: make a schedule, add songs, Bible
passages, announcements, countdowns and the order of service, move and remove items, set the date, title and
status, give tasks and write notes. A file shared with Cantibeam from another app on the phone goes to the schedule
or the chat the member chooses (`Share.razor`; `ShareActivity` on Android, the document types in `Info.plist` on
iOS). Editing songs, templates, the organisation and the profile stay on the portal's web pages.

- **Linking**: the app opens the phone's browser on `/oauth/authorize` with the fixed client id `cantibeam-mobile`,
  the redirect address `cantibeam://link` and PKCE S256 (`MobileLinker`). The member signs in and approves; the link
  has the kind `Mobile`. Every member may link the app, also one who may not link a church computer. The refresh
  token is kept in the phone's protected storage. The link is listed under *Linked apps* and removed there, or by
  signing out in the app.
- **Chat**: `ChatService` and `ChatEndpoints` (the same routes at `/chat/api` for the chat page and at
  `/api/v1/member/chat` for the app). Messages are encrypted on the device: `ChatCrypto` in .NET and
  `wwwroot/js/chat/crypto.js` in the browser must stay each other's mirror. `tests/remote-pages/chat-vectors.json`
  holds vectors made by both; `ChatCryptoTests` and `chat-crypto.test.js` read them, so change both sides together
  and never the format of what is already stored. The chat page (`wwwroot/js/chat/chat.js`) is drawn by script, not
  by Blazor, so decrypted text does not pass the server; its texts come from `Chat.razor` (`Texts()`), and
  `ChatComponentTests` checks that the script and that list ask for the same texts. The design is in
  [design.md](design.md#chat-chat-chatapi-apiv1memberchat).
- **Notifications in the app**: nothing is pushed. `MobileNews` (in `Cantibeam.Mobile.Ui`) asks the portal for the
  chat list and the unread notes, compares them with what it saw last time (kept on the phone) and has the phone
  show a notification for what is new: the chat's name and a count, never a message's text. The open app runs it
  every 30 seconds from `MainLayout`; with the app closed Android runs it from a `JobService` (`NewsJob`, about
  every 15 minutes) and iOS from a background refresh task. So the portal needs no Firebase or Apple push account,
  and a self-hosted portal works the same. The price is the delay; real push would mean a push account of the
  app's publisher, device tokens on the portal and a relay for self-hosted portals. The iOS part compiles but was
  never run on a device.
- **Member API**: `/api/v1/member/*` (`MemberApi.cs`, `MemberPlanner`), for tokens of a mobile link only; a desktop
  or assistant token gets 403, and a mobile token gets 403 on the sync API and on `/mcp`. Everything runs as the
  member, through the same services as the pages. A change takes the schedule's edit lock for the length of the
  call and is refused while someone edits the schedule on the portal. Refusals come as `{ "message": "..." }` in
  the member's language.
- **Pages**: `Cantibeam.Mobile.Ui` holds the pages, the session (`MobileSession`) and the translations
  (`Languages/*.json`, English text as the key). It targets plain .NET, so the pages are tested with bUnit against
  a real portal in `MobileAppTests`, which also fails when a text of the app has no translation in every language.
  What the pages need from the phone is behind `IMobilePlatform`.
- **The app itself**: `Cantibeam.Mobile` only holds the web view, `PhonePlatform` (browser sign-in, protected
  storage) and what Android and iOS need to start it. It needs the MAUI workloads, so it has its own solution:

  ```sh
  dotnet workload install maui-android maui-ios
  dotnet build Cantibeam.Mobile.slnx                                  # both, where the workloads are installed
  dotnet build src/Cantibeam.Mobile -f net11.0-android                 # Android; needs a JDK 17 and the Android SDK
  dotnet publish src/Cantibeam.Mobile -f net11.0-android -c Release    # a signed .aab/.apk needs your keystore
  dotnet build src/Cantibeam.Mobile -f net11.0-ios                     # compiles anywhere; an .ipa needs a Mac with Xcode
  ```

  The app only talks to portals over https: a portal on plain http in the building's network cannot be linked.

## Changing the database

Change the entities or `PortalDbContext`, then add a migration for every database:

```sh
dotnet tool restore
for p in Sqlite MySql SqlServer; do
  dotnet ef migrations add <Name> --project src/Cantibeam.Portal.Data.$p --startup-project src/Cantibeam.Portal.Data.$p --output-dir Migrations
done
```

`HostingTests` checks that no database has model changes without a migration. Migrations run when the portal starts.
