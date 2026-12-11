# Cantibeam Portal: architecture review

| | |
| --- | --- |
| Subject | Cantibeam Portal and the portal client in the desktop app, `Portal` branch, December 2026 |
| Basis | [Software Architecture Document](../architecture.md), the source code, the tests and the deployment files |
| Method | Review of each 4+1 view against the goals in section 2 of the SAD; walk-through of the scenarios in the code; look at coupling, failure behaviour, scalability, operability and evolvability |

## 1. Summary

The architecture fits its purpose well: a small, self-hostable portal for churches that one volunteer can run. The
choices are conventional and well executed. There is one process and one data directory, organisations are
separated in the data layer, the view models can be tested without a browser, and the domain code is shared with
the desktop app.

The review found **no design flaw that blocks a release**. Two defects in failure handling were **fixed during the
review** (AR-1, AR-2). The remaining findings concern three things:

- large uploads, which travel over the interactive connection (AR-3);
- running several instances (AR-4);
- operational procedures, such as rotating the master key (AR-8).

None of these affects the intended deployment, a single instance for one church or a few churches, but they
should be addressed before the portal is offered at scale.

| Severity | Count | Fixed | Open |
| --- | --- | --- | --- |
| High | 0 | 0 | 0 |
| Medium | 4 | 2 | 2 |
| Low | 8 | 0 | 8 |

## 2. Strengths

- **Separation of organisations in depth.**
  - Every organisation-owned entity has a global query filter bound to the context's organisation.
  - Services open their context through `PortalDb.OpenForMemberAsync`, which re-checks on every call that the user
    still exists, still belongs to that organisation and, where needed, is still an owner.
  - The organisation is never taken from the request.

  A forgotten `Where` cannot leak data, and a removed member loses access at once.
- **Layering with one direction of dependency.** The pages only bind. View models hold state and commands.
  Services hold all rules and have no web types. The data project holds only entities and the context.
- **Shared domain with the desktop app.** Schedules are stored in the desktop file format, songs use the same model
  and lyrics formatter, and the export is the normal `.cbschedule` file. This avoids a second model and keeps the
  two programs compatible by construction.
- **Streaming, authenticated encryption of files.** 64 KiB AES-GCM chunks bind the file id, the chunk index and
  the last-chunk flag into the associated data, which stops chunks being reordered, swapped or the file being cut
  off. Large videos never sit in memory, and one key per organisation allows crypto-shredding.
- **Idempotent, paged sync.** Cursors on change versions are guarded by an organisation-wide concurrency token.
  Usage records carry ids made on the device, so a resend is harmless. Three-way file comparison on the client
  carries deletions in both directions.
- **Standards over invention.**
  - Linking is OAuth 2.0 for native apps (PKCE, loopback redirect, rotating refresh tokens with replay detection).
  - Accounts use ASP.NET Core Identity with only the hash replaced (Argon2id).
  - The database layer is EF Core with one migrations assembly per provider.
- **Quality gates in tests.** Coverage is above 90 %. Tests fail on untranslated texts and on model changes
  without a migration. End-to-end tests run the real host in memory, including the desktop client against it.

## 3. Findings

| Id | Severity | Area (view) | Finding | Status |
| --- | --- | --- | --- | --- |
| AR-1 | Medium | Process | Mail is sent inside the request; a failed invitation mail broke the page | Fixed |
| AR-2 | Medium | Physical | `/health` reported healthy without checking its dependencies | Fixed |
| AR-3 | Medium | Process, physical | Uploads of up to 1 GB travel over the Blazor circuit | Open |
| AR-4 | Medium | Physical | Running several instances is only partly supported | Open, documented |
| AR-5 | Low | Development | The data model depends on the sync API's contracts | Open |
| AR-6 | Low | Development | The business layer references the provider migration assemblies | Open |
| AR-7 | Low | Development | Static global state (`CoreText.Translate`, a static `HttpClient`) | Open |
| AR-8 | Low | Physical (operations) | No procedure to rotate the master key | Open |
| AR-9 | Low | Logical | Sync conflicts are decided by device clocks | Open, documented |
| AR-10 | Low | Process | Temporary files go to the system temp folder | Open |
| AR-11 | Low | Physical (operations) | Logs only: no metrics, no audit trail of owner actions | Open |
| AR-12 | Low | Logical | No outbox: a mail that fails is not retried | Open |

### AR-1 Mail inside the request (fixed)

**Observation.** `MemberService.InviteAsync` saved the invitation and then sent the mail in the same call. A mail
server that refused the login or could not be reached threw an exception that was not a `PortalException`. The
view model only catches `PortalException`, so the exception ended the Blazor circuit and the page showed
*Something went wrong*, while the invitation had been saved.

**Resolution.** Delivery failures (`MailSender.IsDeliveryFailure`) are caught, logged and turned into a
`PortalException`. That message tells the owner the invitation was saved but not mailed, and that sending it again
replaces it. The confirmation and password reset flows already handled this. Test:
`MemberTests.A_failed_invitation_mail_is_reported_and_the_invitation_can_be_sent_again`.

### AR-2 Health check without dependencies (fixed)

**Observation.** `/health` returned *Healthy* as long as the process ran, also with an unreachable database server
or a read-only data volume. Container platforms and load balancers would keep sending traffic to a broken instance.

**Resolution.** `PortalHealthCheck` checks that the database answers and that the data directory can be written.
It gives no details in the public answer. Test: `MemberTests.The_health_check_tests_the_database_and_the_data_directory`.

### AR-3 Large uploads over the circuit

**Observation.** Media in the schedule editor and library files are uploaded with Blazor's `InputFile`. The bytes
travel over the SignalR connection in small messages, through the server's circuit. For files of hundreds of MB this
is slow. It keeps the circuit busy (the page does not react during the upload), and a dropped WebSocket loses the
whole upload. The design allows files of up to `MaxUploadMegabytes` (1024 MB by default).

**Recommendation.** Upload through a plain HTTP endpoint instead: a streamed `PUT` or `POST` with antiforgery
protection, for example `/upload/schedule/{id}` and `/upload/library/{kind}`, which reuses the services and the
encrypted store. The page posts the file with `fetch` and shows progress. For very large files, add resumable
chunks. The sync API already uploads this way, so the service side needs no change.

### AR-4 Several instances

**Observation.** The physical view allows several instances with a database server. Locks, versions and tokens
live in the database, so the core works. However:

- the `RetentionJob` runs on every instance at the same time;
- the rate limits are kept in memory per instance, so the effective limit grows with the number of instances;
- Blazor Server needs session affinity, and SQLite cannot be shared.

**Recommendation.** Before offering several instances:

1. Let the retention job take a lease (a row with an expiry, updated with optimistic concurrency), so one instance
   runs it at a time.
2. Accept the per-instance rate limits, or move them to the reverse proxy.
3. Keep the documented requirements: ARR affinity, a database server, a shared data volume.

The [installation guide](../guides/installation.md) already asks for affinity and a database server.

### AR-5 Data model depends on API contracts

**Observation.** `Cantibeam.Portal.Data` references `Cantibeam.Sync` for `LibraryFileKind` and `ScheduleStatus`.
The persistence model and the public API share these types, so a change made for the API (renaming an enum
member) silently changes what is stored. The enums are stored as strings.

**Recommendation.** Move these shared enums to `Cantibeam.Core`, which both layers already use, or give the data
model its own enums and map them in the services. Add a test that the stored string values do not change.

### AR-6 Business layer references the migration assemblies

**Observation.** `Cantibeam.Portal.Services` references `Cantibeam.Portal.Data.Sqlite`, `.MySql` and `.SqlServer`
to pick the migrations assembly in `PortalDatabase`. Choosing the database is a hosting concern, but it now sits in
the business layer and pulls three providers into every consumer of the services.

**Recommendation.** Move `PortalDatabase` and the provider references to the host project, or to a small
`Cantibeam.Portal.Data.Providers` project that the host references. The services only need `PortalDbContext`.

### AR-7 Static global state

**Observation.** `CoreText.Translate` is set once at start-up to the portal's translator. `AiClient` holds a
static `HttpClient`. `PortalText` reads its files into static dictionaries. This works in one process, but it couples
everything to start-up order, and tests that start several hosts share the state.

**Recommendation.** Leave it as it is while the portal is one process; there is no defect. When the AI client
gets more configuration (see the security review, finding S-1), give it an injectable `HttpMessageHandler`.

### AR-8 Rotating the master key

**Observation.** The master key wraps every organisation's data key. The documentation correctly warns that
changing the key makes stored files unreadable. Yet a leaked key, a change of administrator or moving the key into
a key vault all call for rotation, and there is no way to do it.

**Recommendation.** Add a maintenance command, for example `dotnet Cantibeam.Portal.dll rotate-master-key`, that
reads the old and the new key, re-wraps every `Organisation.WrappedDataKey` in one transaction and leaves the files
alone, because they are encrypted with the data keys. Document it next to the backup procedure.

### AR-9 Conflicts decided by device clocks

**Observation.** A song edited on two devices between two syncs is resolved by "last change wins", using the
modification time reported by the device. A device whose clock is wrong can win or lose against a newer edit.

**Recommendation.** Acceptable for the use case (songs are rarely edited in two places at once), and it is
documented. If it becomes a problem, send the portal's change version on which an edit was based, and keep the
losing version as a copy instead of dropping it.

### AR-10 Temporary files

**Observation.** Schedule packages are written to `Path.GetTempFileName()` before they are streamed, and uploaded
packages are unpacked under the system temp folder. In a container that is the writable layer, not the data
volume. Large packages fill the container's disk, and files left behind by a crash are never cleaned up.

**Recommendation.** Use `<data>/tmp`, empty it at start-up, and keep the `DeleteOnClose` handling.

### AR-11 Observability and audit

**Observation.** The portal logs to the console. There are no metrics (request rate, sync duration, mail failures)
and no record of who removed a member, deleted a schedule or changed the retention period. For a multi-church
portal, owners and operators will sooner or later ask "who deleted this?".

**Recommendation.** Turn on OpenTelemetry (ASP.NET Core and EF Core instrumentation), off by default and switched
on with a setting. Keep a short audit log per organisation for owner actions and deletions, visible to owners and
subject to the same retention as other data.

### AR-12 No outbox for mail

**Observation.** Mail is sent while the person waits. A temporary SMTP failure means the mail is lost; the person
has to try again (invitation, resend link, forgot password).

**Recommendation.** Fine for now, and AR-1 makes the failure visible. If mail failures become common, store
outgoing mail in a table and send it from a background job with retries.

## 4. Scenario walk-through

| Scenario (SAD section 3) | Result |
| --- | --- |
| S1 Register | Works as designed; unconfirmed registrations are removed. Registration has no CAPTCHA (see the security review). |
| S2 Invite | Works; failure handling fixed (AR-1). |
| S3 Plan together | Lock, renewal and version check are consistent; large media uploads see AR-3. |
| S4 Link an app | Matches RFC 8252 and RFC 7636; the listener is hardened against stray connections. |
| S5 Sync | Idempotent and paged; conflicts as AR-9. |
| S6 Today's schedule | Final schedules only, as specified. |
| S7 Remove, delete | Removal is immediate for the API and within a minute for open pages; deletion has a 14-day restore window. |
| S8 Retention | Runs hourly; single instance assumed (AR-4). |

## 5. Recommended order of work

1. AR-3 (uploads over HTTP): the most visible to users with large videos.
2. AR-8 (master key rotation): needed before the first real incident.
3. AR-10 and AR-12: small, they make operations more robust.
4. AR-4, AR-11: before offering a portal for many churches.
5. AR-5, AR-6, AR-7: cleanup, when the code around them changes anyway.
