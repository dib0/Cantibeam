# Cantibeam Portal: security review

| | |
| --- | --- |
| Subject | Cantibeam Portal, its sync API and the portal client in the desktop app, `Portal` branch, December 2026 |
| Type | White-box review in the role of a penetration tester: source code, configuration, container image and tests |
| Basis | [Software Architecture Document](../architecture.md), [architecture review](architecture-review.md) |
| Ratings | Critical, High, Medium, Low, Informational; based on likelihood and impact for the intended deployment (a portal on the internet, possibly open to registration) |

## 1. Summary

The portal has a strong security base:

- organisations are separated in the data layer;
- passwords are hashed with Argon2id;
- two-step verification uses TOTP;
- files are encrypted with AES-GCM using one key per organisation;
- app linking follows OAuth 2.0 with PKCE and rotating refresh tokens;
- the Content Security Policy is strict, and every form is protected against cross-site request forgery.

No way was found for one organisation to read another organisation's data, for a member to become an owner, or to
read files without a valid account or app link.

The review found **one High finding**: an owner could make the portal send requests into its own network through
the AI service address (server-side request forgery). It was **fixed** during the review. Four lower findings were
also fixed. The remaining findings are Low or Informational, and most of them are deliberate trade-offs that are
documented below.

| Rating | Found | Fixed | Accepted or open |
| --- | --- | --- | --- |
| Critical | 0 | 0 | 0 |
| High | 1 | 1 | 0 |
| Medium | 1 | 1 | 0 |
| Low | 6 | 3 | 3 |
| Informational | 4 | 0 | 4 |

## 2. Scope and method

**In scope**

- The account pages: registration, sign-in, two-step verification, password reset and e-mail confirmation.
- The interactive pages and their view models.
- The OAuth endpoints (`/oauth/authorize`, `/oauth/token`) and the sync API (`/api/v1/...`).
- Downloads, uploads and the encrypted file store.
- The background retention job and the mail sender.
- The Docker image and the example `docker-compose.yml`.
- The desktop app's portal client: the linker, the loopback listener and token storage.

**Out of scope**

- The hosting platform, the reverse proxy configuration of a particular operator, and the mail server.
- Denial of service with large traffic volumes.

**Method**

1. **Threat model.** The actors are an anonymous internet user, a member of another organisation, a member, an
   owner, a stolen desktop token and a malicious file. The assets are schedules, songs, notes, files, accounts,
   tokens and the master key.
2. **Code review along the trust boundaries.** Every endpoint, every service method that takes an id from the
   client, every place where input reaches a file path, a URL, HTML, SQL, CSV or a ZIP archive, and every outgoing
   connection.
3. **Configuration review.** Security headers, cookies, rate limits, Data Protection, the container user and the
   build context.
4. **Tests.** Each fixed finding has a test that reproduces the attack and fails without the fix.

## 3. Findings

| Id | Rating | Title | Status |
| --- | --- | --- | --- |
| S-1 | High | Server-side request forgery through the AI service address | Fixed |
| S-2 | Medium | Local secrets could end up in a self-built image | Fixed |
| S-3 | Low | Race in the one-time use of authorisation codes and refresh tokens | Fixed |
| S-4 | Low | CSV formula injection through a leading tab | Fixed |
| S-5 | Low | Upload content type from the browser served back on download | Fixed |
| S-6 | Low | Data Protection keys are not encrypted at rest | Open |
| S-7 | Low | Account existence can be learned | Accepted |
| S-8 | Low | Account lockout can be triggered by others | Accepted |
| S-9 | Informational | Registration can be used to send mail to any address | Open |
| S-10 | Informational | Cookie `Secure` flag depends on the request scheme | Accepted |
| S-11 | Informational | `connect-src` allows any WebSocket origin | Open |
| S-12 | Informational | No audit trail of security events | Open |

### S-1 Server-side request forgery through the AI service address (High, fixed)

**Description.** An owner can choose *Other (OpenAI-compatible)* as AI service and enter any address. When a member
asks for an automatic translation, the portal sends a POST to `{address}/chat/completions`, with the API key as a
bearer token, and shows parts of the answer or error to the user.

On a portal open to registration, anyone can become an owner in a minute. That person can make the portal connect
to addresses that only the server can reach:

- the cloud metadata service (`169.254.169.254`, which on some platforms hands out credentials);
- the database server, the admin interfaces on the host or in the Docker network;
- other services on the private network.

**Attack.** Register an organisation, set the AI address to `http://169.254.169.254/latest/` or
`http://10.0.0.5:8080/`, then ask for a translation and read the error message (status code and JSON error text),
or measure how long the request takes, to scan the internal network.

**Impact.** Mapping of the internal network, requests to internal services with the portal's network position, and
possibly reading cloud credentials when an internal service answers in a form that the error message passes on.

**Fix.**

- The AI client now opens its connections through its own connect callback. The callback looks up the name and
  connects only to addresses that the request's `AiConfig.AllowAddress` filter accepts. The check is made when the
  connection opens, so redirects and names that change their address (DNS rebinding) cannot get around it.
- The portal sets the filter to `NetworkAddresses.IsPublic`, which refuses:
  - loopback, RFC 1918 and unique local addresses;
  - link-local addresses (including the metadata service);
  - shared address space, multicast, reserved ranges, IPv4-mapped IPv6 and NAT64 prefixes.
- When the settings are saved, an address that is plainly private (an IP literal, `localhost`, a single-label name,
  `.local` or `.internal`) is refused at once, with a clear message.
- Operators who run their own AI server next to the portal (such as Ollama) can allow private addresses with
  `Portal__AllowPrivateAiAddresses=true`. The installation guide advises against this on a portal open to
  registration.
- The desktop app is not affected; there the user and the machine are the same party.

**Tests:**

- `NetworkAddressTests`: 27 cases;
- `NoteAndSongTests.Ai_servers_on_the_portals_own_network_are_refused_unless_allowed`;
- `AiClientTests.Addresses_the_filter_refuses_are_never_connected_to`.

### S-2 Local secrets in a self-built image (Medium, fixed)

**Description.** `.dockerignore` excluded `bin`, `obj` and `data`, but not `appsettings.Development.json`. A developer
who puts an SMTP password or a master key in that file (as the file's name invites) and then builds the image
locally copies the file into `/app`. Anyone who gets the image, for example from a registry, can read it with
`docker cp` or by unpacking the layers.

**Fix.** `.dockerignore` now excludes `**/appsettings.Development.json`, `**/secrets.json` and `**/*.pfx`. The
images built by the workflow were never affected, since the committed file has no secrets. Developers are advised
to keep secrets in user secrets (`dotnet user-secrets`, id `cantibeam-portal`) or in environment variables.

### S-3 Race in one-time codes and refresh tokens (Low, fixed)

**Description.** The token endpoint read the authorisation code or refresh token, checked that it was unused, and
then marked it used in a second statement. Two requests with the same code at the same moment could both pass the
check. For the refresh token this defeated reuse detection: an attacker with a stolen refresh token who raced the
real app could get a valid token pair without the link being revoked.

**Fix.** The code and the refresh token are now claimed in one conditional update (`UPDATE ... WHERE Id = @id AND
unused`). Only the request that changes the row goes on. For a refresh token, a lost race counts as reuse and
revokes the link. Test: `AppLinkTests.A_code_or_refresh_token_sent_twice_at_once_gives_tokens_once`.

### S-4 CSV formula injection through a leading tab (Low, fixed)

**Description.** Usage reports are exported as CSV. Fields that start with `=`, `+`, `-` or `@` were already
prefixed with an apostrophe, so spreadsheet programs show them as text. A leading tab was not handled, and some
programs strip it and then evaluate what follows. Song titles and authors come from members, so a member could
plant a formula that runs when an owner opens the report.

**Fix.** A leading tab is now neutralised in the same way. Test: `UsageReportsTests` (`Csv.Quote("\t=1+1")`).

### S-5 Content type of uploads (Low, fixed)

**Description.** For files attached to a schedule, the content type that the browser sent was stored and returned on
download. A member could upload a file declared as `text/html` or `image/svg+xml` with script in it.

**Mitigations already in place:**

- downloads are sent with `Content-Disposition: attachment` and `X-Content-Type-Options: nosniff`;
- the CSP forbids inline script.

In current browsers, these already prevented execution.

**Fix (defence in depth).** Only plain `image/*`, `video/*` and `audio/*` types (no SVG or XML), PDF, PowerPoint,
OpenDocument presentation and ZIP are stored. Any other type becomes `application/octet-stream`. Test:
`ContentTypeTests`.

### S-6 Data Protection keys at rest (Low, open)

**Description.** ASP.NET Core Data Protection keys protect the sign-in cookie, the antiforgery tokens and the
two-step remember-me cookie. They are kept in `<data>/keys` without an XML encryptor; the log says so at start-up.
Anyone who can read the data volume can forge a sign-in cookie for any user.

**Assessment.** The same person can also read the database and the master key in the same volume, unless the master
key comes from an environment variable or a key vault. In that case, these keys are the weakest part of the volume.

**Recommendation.** Protect the key ring with a certificate (`ProtectKeysWithCertificate`) or with Azure Key Vault
when it runs there, and keep the data volume readable only by the container user (already the case in the image).

### S-7 Account existence can be learned (Low, accepted)

**Description.**

- Registering with an address that already has an account gives *An account with this e-mail address already
  exists*.
- Inviting such an address gives a similar message to an owner, also when the account belongs to another
  organisation.

Sign-in, password reset and resending the confirmation link give the same answer whether or not the account
exists.

**Assessment.** This is accepted for usability: people need to know why they cannot register. Registration and
invitations are rate limited (20 requests a minute per client IP address), which limits bulk lookup. If the portal grows,
change both messages to "we sent you an e-mail", and send the existing account holder a mail instead.

### S-8 Lockout can be triggered by others (Low, accepted)

**Description.** Five wrong passwords lock an account for 15 minutes. Someone who knows a member's e-mail address
can keep that member locked out by trying wrong passwords every 15 minutes.

**Assessment.** This is the usual trade-off against password guessing, and the rate limit slows the attacker. The
lockout ends by itself, and a password reset still works during it. Acceptable for this user group.

### S-9 Registration sends mail to any address (Informational, open)

**Description.** On a portal open to registration, anyone can enter another person's address and make the portal
send a confirmation mail to it. The rate limit is per client address, not per e-mail address. Someone with many
client addresses could use the portal to send unwanted mail, which harms the sender reputation of the operator's mail
domain.

**Recommendation.** Limit the confirmation mails per address (for example three a day), or turn off registration
(`Portal__RegistrationEnabled=false`) on portals that do not need it. Invitations still work then.

### S-10 Cookie Secure flag (Informational, accepted)

**Description.** The authentication cookie uses `SecurePolicy = SameAsRequest`, so it gets the `Secure` flag only
when the request came in over HTTPS. Behind a reverse proxy that terminates TLS, this relies on the forwarded
headers, which the portal processes.

**Assessment.** Correct in the documented setups. HSTS is sent outside development. The setting allows running the
portal over plain HTTP on `localhost` for testing.

### S-11 WebSocket origins in the CSP (Informational, open)

**Description.** The CSP has `connect-src 'self' ws: wss:`. That allows scripts to open WebSockets to any host.
Because no inline or third-party script is allowed, this cannot be used without another script injection flaw.

**Recommendation.** Narrow it to `'self'` once older Safari versions (which did not count WebSockets as `'self'`)
no longer matter for the users.

### S-12 No audit trail (Informational, open)

**Description.** Sign-ins, failed sign-ins, lockouts, role changes, removed members, linked and revoked apps, and
reused refresh tokens are logged to the console, but there is no record that owners can see, and logs are not
kept by default.

**Recommendation.** See architecture review finding AR-11. A short audit log per organisation would also help owners
notice a stolen account.

## 4. Verified controls

These attacks were tried in the code and found to be blocked. The tests named below show it.

| Area | Attempt | Result |
| --- | --- | --- |
| Separation of organisations | Use an id of another organisation's schedule, song, note, file, member or invitation | Not found: global query filters and `OpenForMemberAsync` (`ScheduleTests.Organisations_never_see_each_others_schedules`, `WebSyncTests.Members_only_download_what_is_theirs`) |
| Authorisation | A member calls an owner-only service method, a removed member keeps using an open page | Refused; the membership is checked on every call |
| Authentication | Brute force, weak hashes, hostile stored hashes | Argon2id, rehash on sign-in, lockout and rate limits (`SecurityTests`) |
| Two-step verification | Skip the second step, reuse a recovery code | Refused by Identity; recovery codes work once |
| E-mail confirmation | Sign in before confirming; learn whether an address is unconfirmed | Refused; the hint appears only with the right password |
| OAuth | Redirect to a non-loopback address, wrong PKCE verifier, code reuse, refresh token reuse | Refused; reuse revokes the link (`AppLinkTests`, `WebSyncTests`) |
| Open redirect | `returnUrl` to another host, `//host`, `/\host` | Only local paths (`SafeReturnUrl`, `WebAccountTests`) |
| Cross-site request forgery | POST to account pages and downloads without a token | Refused (antiforgery on every form) |
| Cross-site scripting | Markup in song texts, names, notes and file names | Encoded by Razor; the one `MarkupString` is encoded first; strict CSP |
| Path traversal | `..`, absolute paths, device names in library names and ZIP entries | Refused (`LibraryPath`, archive checks) |
| ZIP bombs | Deep nesting, many entries, a huge uncompressed size | Limited by `ArchiveLimits` |
| File tampering | Swap, reorder or cut off chunks, move a file to another organisation | Decryption fails (`SecurityTests`) |
| SQL injection | Any input | EF Core parameters only; no raw SQL with input |
| Server-side request forgery | AI service address | Fixed (S-1) |
| Container | Run as root, secrets in the image | Non-root user; build context fixed (S-2) |
| Desktop loopback listener | Other local processes or web pages sending to the redirect port | Only the expected path and `state` are accepted, once |

## 5. Residual risk and advice for operators

- Keep the master key outside the data volume (`Portal__MasterKey` from a secret store), and keep backups of the
  volume and the key apart.
- Turn off registration on a portal that serves only one church.
- Leave `Portal__AllowPrivateAiAddresses` off unless the portal is closed to registration.
- Put the portal behind a reverse proxy with TLS, as in the installation guide, and keep the image up to date.
- Check the logs for "used twice; the link is revoked". This means a refresh token has leaked.
