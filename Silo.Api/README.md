# Silo.Api

ASP.NET Core Web API for [Silo](https://github.com/sirconscious/Silo-2), the tiny
container engine. It creates, lists, starts, stops, updates and deletes Alpine
containers, and keeps their records and events in Postgres.

Users log in, and every container belongs to a **group** (the tenant). See
[Accounts, groups and roles](#accounts-groups-and-roles).

## Structure

```
Silo.Api/
├── Program.cs                     wiring: Npgsql data source, DAOs, service, CORS, error mapping
├── Controllers/
│   ├── ContainersController.cs    HTTP endpoints, no logic
│   ├── EventsController.cs        events of every container: pages, filters, CSV export
│   ├── AuthController.cs          signup, login, logout, me, password
│   ├── GroupsController.cs        groups, members, invites sent by a group
│   ├── InvitesController.cs       the logged-in user's invites (by id or by link token)
│   └── AdminController.cs         site admin: users, group approval, quotas
├── Services/
│   ├── ContainerService.cs        joins the engine and the DAOs; one action at a time (lock)
│   ├── GroupService.cs / InviteService.cs / AdminService.cs
│   ├── Quotas.cs                  per-group limits, checked on create and on limits changes
│   ├── QrCodes.cs                 QR codes as PNG (QRCoder): invite links, authenticator setup
│   ├── Auth/                      AuthService, TokenService (JWT cookie), TwoFactorService (TOTP), AccessService
│   │                              (who may do what in which group), GroupRoles (the roles)
│   ├── Email/                     IEmailSender: ResendEmailSender, LogEmailSender; templates
│   ├── ReportService.cs           gathers the PDF report's data (usage, processes, packages, events)
│   ├── ReportDocument.cs          the PDF layout (QuestPDF)
│   ├── EngineErrors.cs            engine failure code -> status, title, plain message
│   └── Errors.cs                  NotFoundException (404), NotRootException (503)
├── Dao/                           DAO pattern, plain ADO.NET (Npgsql), parameterized SQL
│   ├── IContainerDao.cs / ContainerDao.cs
│   ├── IEventDao.cs / EventDao.cs
│   └── UserDao.cs, GroupDao.cs, InviteDao.cs
├── Models/                        ContainerRecord, ContainerEvent, request bodies
├── Data/
│   ├── schema.sql                 tables, applied at startup (IF NOT EXISTS)
│   ├── SchemaInitializer.cs
│   └── StartupTasks.cs            JWT key, moving old containers to the Default group
└── Engine/                        vendored copy of Silo-2 (see below)
    ├── Container.cs
    └── helpers/*.sh               + resume.sh (new)
```

Layers: **Controller → ContainerService → (Engine `Container`, DAOs) → Linux / Postgres.**

### Why the engine is vendored (copied), not a project reference

`Engine/` is a copy of `src/Silo/Container.cs` and `src/Silo/helpers/` from
Silo-2 commit `369f484`. A project reference would point at a folder outside
this repo (`../Silo2/...`), which breaks for anyone who clones only this repo,
and Silo-2 is an executable with its own demo `Program.cs`. The API also needs
a few engine changes (below). Every change in `Container.cs` is marked `API:`,
so it's easy to port them back to Silo-2 later and switch to a reference then.

Engine changes:

- `Container.Load(id, hostname, memory, cpu, pids, ip, started)` rebuilds a
  container from its DB record, because the constructor always makes a new ID.
  The values go through the same checks as the setters.
- `IsStarted` is public.
- `Resume()` + `helpers/resume.sh`: starts a **stopped** container again with
  the same files and IP. `start.sh` can't, because it refuses a container whose
  files exist. `resume.sh` also recreates the cgroup and network namespace
  when a reboot removed them.
- `UsedIps()` is public, so the API reserves the IP at creation.
- Hostname and memory checks use `\z` instead of `$` (a trailing `\n` passed).

## Database

Postgres 17 (`my-postgres` in Docker, `localhost:5433`, db `mydb`). The
connection string is in `appsettings.json` (`ConnectionStrings:Silo`); override
it with the env var `ConnectionStrings__Silo`.

- `containers`: id (12 hex), group_id (NOT NULL), hostname, memory, cpu_percent, max_pids, ip
  (unique, reserved at creation), status (`created` / `running` / `stopped`),
  created_at, updated_at, started_at, stopped_at.
- `container_events`: id, container_id (FK, deleted with the container),
  group_id, type, message, created_at. Indexes: `(container_id, id)`, `(type, id)` and a
  trigram index on `message` (pg_trgm) for the Logs search.

- `users`: email (stored lowercase, unique), name, password_hash (ASP.NET
  `PasswordHasher`), role (`user` / `admin`), disabled, token_version (bumped
  on password change or disable: it logs out every session).
- `groups`: name, description, status (`pending` / `active` / `rejected` /
  `suspended`), status_reason, quotas (max_containers, max_memory,
  max_cpu_percent, max_pids).
- `group_members`: group_id, user_id, role, blocked. One owner per group
  (partial unique index).
- `group_invites`: group_id, email, role, token_hash (SHA-256 of the link's
  token; the token itself is never stored), status, expires_at (7 days).
- `app_settings`: the generated JWT signing key.
- `user_totp`: two-factor secret (encrypted), pending secret during setup,
  enabled, last used time step. `user_recovery_codes`: SHA-256 hashes, used_at.
- `data_protection_keys`: ASP.NET Data Protection's keys (they encrypt the
  two-factor secrets).

The status in the DB is checked against the system (the cgroup's process list)
on every read, so after a reboot or a crash it becomes `stopped` by itself and
a `status_changed` event is logged.

## Endpoints

Base URL `http://localhost:5014`. JSON in camelCase. OpenAPI document at
`/openapi/v1.json`. Everything except `/api/health`, signup and login needs
the login cookie. The container, events, stats and report endpoints only
see the groups the user is in: `GET /api/containers?groupId=3` (required for
non-admins; an admin may leave it out to see every group), and `groupId` in
the body of `POST /api/containers`. Auth, group, invite and admin endpoints
are listed in [Accounts, groups and roles](#accounts-groups-and-roles).

| Method | Path | Body | Result |
| --- | --- | --- | --- |
| GET | `/api/health` | | `{ status, root }` |
| GET | `/api/containers` | | list of containers |
| GET | `/api/containers/{id}` | | one container |
| POST | `/api/containers` | `{ groupId, hostname?, memory?, cpuPercent?, maxPids?, ip? }` | 201, status `created` (nothing runs yet) |
| POST | `/api/containers/{id}/start` | | `created` → start, `stopped` → resume |
| POST | `/api/containers/{id}/stop` | | kills its processes, keeps files and IP |
| PATCH | `/api/containers/{id}/limits` | `{ memory?, cpuPercent?, maxPids? }` | applied live if running |
| DELETE | `/api/containers/{id}` | | 204, stops and removes everything |
| GET | `/api/containers/{id}/events?limit=100` | | events, newest first |
| GET (WebSocket) | `/api/containers/{id}/shell?cols=80&rows=24` | | web shell, see below |
| GET | `/api/containers/{id}/packages` | | installed Alpine packages |
| GET | `/api/containers/{id}/packages/search?q=jq` | | search the Alpine repositories |
| POST | `/api/containers/{id}/packages` | `{ packages: ["htop","curl"] }` | `apk add`, returns its output + the new list |
| DELETE | `/api/containers/{id}/packages/{name}` | | `apk del` |
| GET | `/api/events?containerId&type&from&to&q&before&after&last&limit` | | one page of every container's events, see Logs |
| GET | `/api/events/types` | | the event types that exist |
| GET | `/api/events/export.csv?<same filters>` | | every matching event as CSV (streamed) |
| GET | `/api/report.pdf` | | PDF report of every container, see Report |
| GET | `/api/containers/{id}/report.pdf` | | PDF report of one container |
| GET | `/api/stats` | | live usage of the host and every container |
| GET | `/api/containers/{id}/stats` | | live usage of one container + its processes |

Defaults (from the engine): hostname `silo`, memory `100M`, cpu `50`, pids
`20`, IP = lowest free in `10.0.0.2`–`10.0.0.254`.

Errors are problem details (`{ title, detail, status }`): 400 invalid value,
401 not logged in, 403 not allowed (role, group not active, over quota,
foreign Origin), 404 unknown id or another group's, 409 wrong state (e.g. start a running container) or IP taken,
503 not running as root, 500 the DB failed.

When the engine fails (start, stop, limits, delete), the answer says why in
plain words and adds two fields: `code`, a stable reason the UI can rely on,
and `output`, the raw script output (shown collapsed in the UI). The helper
scripts print the reason as a `silo-error: <code>` line on stderr
(`Engine/helpers/common.sh`); `Services/EngineErrors.cs` turns it into a
status, a title and one sentence that says what to do.

| code | status | when |
|---|---|---|
| `out_of_memory` | 422 | the kernel killed the container while it started (memory limit too low) |
| `pids_limit` | 422 | a fork failed: Max processes too low |
| `invalid_limit` | 422 | the kernel refused a limit |
| `image_missing` | 503 | `/var/lib/silo/images/alpine` isn't there (run setup-alpine.sh) |
| `cgroup_unavailable` | 503 | no cgroups v2 with cpu, memory and pids |
| `network_setup` / `network_isolation` | 503 | bridge/NAT (iptables) or group rules (nftables) failed |
| `network` | 500 | the container's namespace/veth/IP failed |
| `disk_full` | 507 | no space left to copy the image |
| `files_missing` | 409 | a stopped container's files are gone |
| `already_exists` / `network_conflict` | 409 | leftovers of an earlier run with the same ID |
| `ip_in_use` / `no_free_ip` | 409 | IP conflict |
| `stop_timeout`, `delete_busy`, `not_started` | 500 / 409 / 409 | stop, delete, limits |
| `launch_failed` | 500 | anything else while starting (the log is in `output`) |

Memory below 4M is refused (400) on create and on limits: starting a
container takes 2 to 3 MB, and a number without a unit is bytes (`20` is
20 bytes, not 20 MB).

A container object:

```json
{
  "id": "3f9a1c2b7d4e", "hostname": "web", "memory": "64M",
  "cpuPercent": 30, "maxPids": 15, "ip": "10.0.0.2", "status": "running",
  "createdAt": "...", "updatedAt": "...", "startedAt": "...", "stoppedAt": null
}
```

## Packages

The image is Alpine: BusyBox gives the basic commands, and apk installs the
rest (bash, curl, htop, vim...). `helpers/packages.sh` finds the container's
PID 1 like `shell.sh`, joins its cgroup (so apk counts against its limits),
and runs apk inside it with `nsenter`. The first search or install downloads
the package index (`apk update`).

- Package names are checked twice (C# and bash): lowercase letters, digits
  and `. _ + -`, not starting with `-`, at most 20 at once. They are passed
  as arguments, never through a shell.
- A failed apk (unknown package, no network) returns 422 with apk's output
  in `output`.
- The base system (busybox, apk-tools, musl, alpine-baselayout...) can't be removed.
- Installs and removals are logged (`packages_installed`, `packages_removed`).
- apk can take seconds, so it doesn't hold the API's global lock.

## Logs (events of every container)

`GET /api/events` returns `{ items, total, offset, hasNewer, hasOlder }`,
newest first, `limit` 1–200 (default 50).

- **Pages use a cursor, not OFFSET**: `before={id}` is the next (older) page,
  `after={id}` the previous (newer) one, `last=true` the oldest page, nothing
  the newest. Postgres walks the primary key (or `(container_id, id)` /
  `(type, id)`) from the cursor, so page 4000 costs the same as page 1 (about
  1 ms for the rows). `total` and `offset` (events newer than the page, for
  "page X of Y") come from one count query over the filtered rows.
- Filters, all optional and combined: `containerId`, `type` (repeat it for
  several), `from` / `to` (ISO timestamps, `to` exclusive), `q` (text in the
  message or the hostname, case-insensitive; `%` and `_` are literal). All
  values are SQL parameters.
- `export.csv` takes the same filters and streams every matching row from
  Postgres straight to the response (nothing is held in memory): columns
  `id,time,container_id,hostname,type,message`, RFC 4180 quoting, and a `'`
  before a field starting with `= + - @` so spreadsheets don't run it as a formula.

Tested with 200,000 events: a page in 15–40 ms with filters, ~100 ms when the
whole table is counted, a search in 5–100 ms, the full export (16 MB) in ~1 s.

## Report (PDF)

`/api/report.pdf` (every container) and `/api/containers/{id}/report.pdf`
(one) build a PDF with [QuestPDF](https://www.questpdf.com) (Community
license: free for individuals and companies under $1M yearly revenue):

- host CPU, memory and load average;
- a table of the containers (status, IP, CPU / memory / PIDs against limits,
  package count);
- per container: settings, usage now with bars (CPU, memory, processes) and
  the memory split, peak memory, OOM kills, network, CPU throttling, the top
  15 processes, the installed packages (those added on purpose with their
  version and description, then the base system), and the last 25 events.

CPU is a rate, so the report reads the counters twice, one second apart:
expect 1–3 s. Packages need the container running and the API running as
root; otherwise the report says so and still builds. Only QuestPDF's bundled
font (Lato) is used, so no system fonts are needed. Times are UTC.

## Live usage (stats)

`Services/StatsService.cs` only reads files the kernel keeps up to date, so it
needs no script, no lock and (mostly) no root:

- the container's cgroup `/sys/fs/cgroup/silo/<id>`: `cpu.stat` (usage,
  throttling), `memory.current` / `memory.max` / `memory.peak` / `memory.stat`
  (processes vs cache vs kernel) / `memory.events` (OOM kills),
  `pids.current` / `pids.max`;
- the host end of its network cable, `/sys/class/net/veth<first 8 of id>/statistics`
  (what the host receives, the container sent);
- `/proc/<pid>/stat`, `status`, `cmdline` for each process of the cgroup, and
  `/proc/stat`, `/proc/meminfo`, `/proc/loadavg` for the host.

CPU % (percent of one core, like `top`) and bytes per second are the change
since the previous sample, which the service keeps in memory. Disk I/O isn't
shown: the `io` controller isn't enabled for the silo cgroups.

## Web shell

`/api/containers/{id}/shell` is a WebSocket to `/bin/sh` inside a running
container, on a real pseudo-terminal (`Engine/Pty.cs`), so prompts, Ctrl+C,
colors, `vi` and `top` work.

- Browser to API: JSON text messages, `{"type":"input","data":"ls\r"}` and
  `{"type":"resize","cols":120,"rows":30}`.
- API to browser: binary messages, the raw terminal output.
- The API closes the socket when the shell exits (code 1000), and kills the
  shell when the browser leaves. If the shell can't open (unknown id, not
  running, not root), the socket closes with code 1008 and the reason.
- `shell_opened` and `shell_closed` events are logged.
- The login cookie comes with the WebSocket request, so the shell is checked
  like any other endpoint: the role needs the Shell permission (not
  supervisors) and the group must be active.
- Browsers don't apply CORS to WebSockets, so the API checks the `Origin`
  header against `Cors:Origins` itself (403 otherwise). Without that, any web
  page open in the browser could get a root shell.

How it runs: `Container.OpenShell()` opens the pty's master, then starts
`bash -c 'exec env -i ... setsid --ctty bash shell.sh <id> <>/dev/pts/N'`,
so .NET never forks, like the rest of the engine (`shell.sh` is unchanged).

## Accounts, groups and roles

### Login

- `POST /api/auth/signup` `{ email, name, password }` (8+ characters) and
  `POST /api/auth/login` `{ email, password }` set the `silo_auth` cookie: a
  JWT (HS256, 7 days), httpOnly, SameSite=Lax. `POST /api/auth/logout` clears
  it. `GET /api/auth/me`, `PATCH /api/auth/me` `{ name }`,
  `POST /api/auth/password` `{ currentPassword, newPassword }`.
- Every request reloads the user: a disabled or deleted user, or a token
  issued before a password change, gets 401 at once.
- The signing key is `Jwt:Key` (base64, 32+ bytes) if set; otherwise one is
  generated at the first start and kept in `app_settings`.
- Signup and login are rate limited (`RateLimits:AuthPerMinute`, default 10
  per IP), invites too (`RateLimits:InvitesPerHour`, default 30 per user).
- Unsafe requests (POST, PATCH, DELETE) from a browser must come from an
  origin in `Cors:Origins` (CSRF protection on top of SameSite).

### Creating the site admin

Sign up in the web UI, then, from the `publish` folder (no sudo needed, it
only touches the database):

```bash
./Silo.Api make-admin you@example.com
```

Or set `Admin:Email` and `Admin:Password` (and optionally `Admin:Name`) in
configuration (user-secrets, env vars `Admin__Email`..., or
`appsettings.json`): at startup the API creates that account, or promotes it
if it exists. The first admin becomes the owner of the `Default` group (below).
Admins can then promote other users from the Users page.

### Groups

- Anyone logged in can create a group (`POST /api/groups` `{ name, description? }`).
  It is **pending**: members can be invited, but no container can be created
  or started until a site admin approves it. The owner is emailed when it is
  approved, rejected or suspended.
- Suspending (or rejecting) a group stops its running containers; nothing can
  be started again until it is active.
- Containers created before groups existed are moved, at the first start, to
  an active group named `Default`, owned by the first admin.
- A user can be in several groups. Not being a member of a group gives 404
  (as if it didn't exist), being a member without the right gives 403.

### Roles

| Role | View (containers, monitor, logs, reports) | Containers (create, start, stop, limits, delete, packages) | Shell | Members and invites | Group settings |
| --- | --- | --- | --- | --- | --- |
| Owner | yes | yes | yes | yes | yes |
| Co-owner | yes | yes | yes | no | no |
| Supervisor | yes | no | no | no | no |

Site admins can do everything in every group. Roles are defined in one place,
`Services/Auth/GroupRoles.cs`: a role is a set of `GroupPermission` flags, so a
new role is one line there (plus its label in the web UI's `lib/api.ts`).

Owner actions on members: change role (giving `owner` transfers ownership),
kick, block (removes them and refuses future invites), unblock. Members can
leave; the owner must transfer ownership or delete the group first.

### Quotas

Per group: `maxContainers`, and per container `maxMemory`, `maxCpuPercent`,
`maxPids`. Checked when a container is created and when its limits change
(403 with the reason). New groups get `Quotas:Default` (5 containers, 256M,
50 %, 64 pids unless configured); an admin changes them per group.

### Invites and email

- `POST /api/groups/{id}/invites` `{ email, role }` (owner). The person gets an
  email with a link `{App:FrontendUrl}/invites/{token}` (default
  `http://localhost:3000`), and sees the invite under Notifications
  (`GET /api/invites`, `POST /api/invites/{id}/accept|decline`). Only the
  account with that email can accept it, so a forwarded link is useless.
  Links expire after 7 days.
- Email goes through [Resend](https://resend.com). The API key is read from
  `Resend:ApiKey`; keep it out of git with user-secrets:

  ```bash
  cd Silo.Api && dotnet user-secrets set "Resend:ApiKey" "re_..."
  ```

  The API also reads the user-secrets of the user who ran `sudo`, so this works
  for `sudo ./Silo.Api` too. The sender is `Email:From` (default
  `Silo <onboarding@resend.dev>`; that test sender only delivers to the email
  of the Resend account, so set your own verified domain to invite anyone).
  Without a key, emails are written to the API's log instead.
- If sending fails, the invite is still created (the response says
  `emailSent: false` and why); the person still sees it under Notifications.
- The response also has the `link` and a QR code of it (`qrPng`, a PNG data
  URI made with QRCoder), so the owner can share it another way (chat, a
  phone scanning the screen). `POST /api/groups/{id}/invites/{inviteId}/link`
  makes a new link + QR for a pending invite, valid 7 more days. The token is
  only stored hashed, so the previous link can't be shown again and stops
  working.

### Two-factor login (TOTP)

Optional, per user, from the Account page. Works with any authenticator app
(Google Authenticator, Authy, Microsoft Authenticator, 1Password...): RFC 6238,
6 digits, 30 seconds, SHA-1, issuer `Silo` (Otp.NET).

- `POST /api/auth/2fa/setup` makes a random 160-bit secret and returns it as an
  `otpauth://` URI, a QR code (`qrPng`) and text. It is kept as *pending*:
  nothing changes until `POST /api/auth/2fa/enable` `{ code }` gets a right
  code, so a bad scan can't lock anyone out. Enabling returns 10 one-time
  recovery codes (shown once, stored as SHA-256 hashes) and logs out the
  other sessions.
- Login: `POST /api/auth/login` with the right password answers
  `{ twoFactorRequired: true }` and sets a 5-minute `silo_2fa` cookie (a JWT
  with another audience, so it can't be used as a login), not the login
  cookie. Then `POST /api/auth/login/2fa` `{ code }` or `{ recoveryCode }` sets
  the login cookie. Both steps are rate limited.
- A code is accepted once (the last used 30 s step is kept), with one step of
  clock drift either way. A recovery code works once.
- `GET /api/auth/2fa` (on/off, recovery codes left),
  `POST /api/auth/2fa/disable` and `POST /api/auth/2fa/recovery-codes` (new
  codes; the old ones stop working) both need `{ code }` or `{ recoveryCode }`.
- Lost phone and recovery codes: an admin turns it off with
  `DELETE /api/admin/users/{id}/2fa` (Users page, "Reset 2FA").
- The secrets are encrypted with ASP.NET Data Protection. Its key ring is kept
  in the `data_protection_keys` table, so it is the same whether the API runs
  as root or not and survives restarts. The keys themselves aren't encrypted
  at rest (the API logs a warning about it at startup): whoever can read the
  database can decrypt the secrets, as with the JWT key in `app_settings`.

### Admin endpoints

| Method | Path | Body |
| --- | --- | --- |
| GET | `/api/admin/users` | |
| PATCH | `/api/admin/users/{id}` | `{ role?, disabled?, name? }` |
| DELETE | `/api/admin/users/{id}` | (refused while they own a group) |
| DELETE | `/api/admin/users/{id}/2fa` | turns off their two-factor login |
| GET | `/api/admin/groups?status=pending` | |
| POST | `/api/admin/groups/{id}/status` | `{ status: active/rejected/suspended, reason? }` |
| PATCH | `/api/admin/groups/{id}/quota` | `{ maxContainers, maxMemory, maxCpuPercent, maxPids }` |
| POST | `/api/admin/groups/{id}/members` | `{ email, role }` (adds without an invite) |

Groups: `GET/POST /api/groups`, `GET/PATCH/DELETE /api/groups/{id}`,
`POST /api/groups/{id}/leave`, `GET /api/groups/{id}/members`,
`PATCH|DELETE /api/groups/{id}/members/{userId}`,
`POST /api/groups/{id}/members/{userId}/block|unblock`,
`GET|POST /api/groups/{id}/invites`, `DELETE /api/groups/{id}/invites/{inviteId}`.

### Network isolation between groups

All containers share the bridge `silo0`, so by default any container can reach
any other. `Engine/helpers/net-isolate.sh` (run at every start, removed at
delete) adds the container's veth to nftables rules in their own tables:

- `bridge silo_isolation`: a frame switched between two ports of `silo0` is
  accepted only if both ports belong to the same group; anything else, and a
  port not yet registered, is dropped (fail closed). Other bridges (docker0,
  virbr0) are untouched.
- `inet silo_isolation`: drops packets routed from `silo0` back into `silo0`,
  so a container can't go around the rule through the gateway.

Containers still reach the host and the internet. The rules don't survive a
reboot (neither do the containers); the API restores them at startup for
running containers. Check them with `sudo nft list table bridge silo_isolation`.

## Run

The engine needs root (cgroups, namespaces, network), so publish
self-contained (root's PATH has no `dotnet`) and run with sudo:

```bash
# once: the Alpine image, from the Silo-2 repo
sudo bash scripts/setup-alpine.sh

cd Silo.Api
DOTNET_ROOT=~/.dotnet ~/.dotnet/dotnet publish -c Release -r linux-x64 --self-contained -o ../publish
cd ../publish && sudo ./Silo.Api
```

Without sudo (e.g. `dotnet run` while working on the frontend) the API starts,
and create/list/get/limits on stopped containers work, but start, stop and
delete return 503.

CORS allows `http://localhost:3000` (Next.js dev server); change `Cors:Origins`
in `appsettings.json` (and `App:FrontendUrl`, used in email links).

At the first start with this version, the API creates the account tables and
moves existing containers to the `Default` group. Then create the admin (see
[Creating the site admin](#creating-the-site-admin)).

## Known limitations

- Stop is SIGKILL (engine behaviour).
- One action at a time for all containers (a single lock). Fine for a small
  engine; each action takes about a second.
- The hostname and IP can't change after creation.
- The engine's own limits apply: one image (alpine), fixed command, no port
  publishing, at most 253 containers.
- Signup doesn't verify the email address. Invites are still safe (only the
  account with the invited address can accept), but anyone can create an
  account with any address. Add a verification email before opening signup
  to the internet.
- No "forgot password" flow yet: an admin can't reset a password from the UI;
  a user changes theirs on the Account page.
- The cookie is not `Secure` on plain http (localhost). Behind HTTPS set
  `Auth:SecureCookie` to `true`.
- The Resend test sender (`onboarding@resend.dev`) only delivers to the
  Resend account's own address.
