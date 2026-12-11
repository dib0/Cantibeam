# Developing the Cantibeam Portal

## Projects

| Project | What it holds |
| --- | --- |
| `Cantibeam.Sync` | The sync API contracts, shared by the portal and the desktop app |
| `Cantibeam.Portal.Data` | Entities and `PortalDbContext` (organisation filters) |
| `Cantibeam.Portal.Data.Sqlite`, `.MySql`, `.SqlServer` | One migrations assembly per database |
| `Cantibeam.Portal.Services` | All business rules; no web code |
| `Cantibeam.Portal` | Blazor pages (views), view models, account pages, OAuth and the sync API |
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

## Changing the database

Change the entities or `PortalDbContext`, then add a migration for every database:

```sh
dotnet tool restore
for p in Sqlite MySql SqlServer; do
  dotnet ef migrations add <Name> --project src/Cantibeam.Portal.Data.$p --startup-project src/Cantibeam.Portal.Data.$p --output-dir Migrations
done
```

`HostingTests` checks that no database has model changes without a migration. Migrations run when the portal starts.
