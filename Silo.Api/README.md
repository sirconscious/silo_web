# Silo.Api

ASP.NET Core Web API for [Silo](https://github.com/sirconscious/Silo-2), the tiny
container engine. It creates, lists, starts, stops, updates and deletes Alpine
containers, and keeps their records and events in Postgres.

## Structure

```
Silo.Api/
├── Program.cs                     wiring: Npgsql data source, DAOs, service, CORS, error mapping
├── Controllers/
│   ├── ContainersController.cs    HTTP endpoints, no logic
│   └── EventsController.cs        events of every container: pages, filters, CSV export
├── Services/
│   ├── ContainerService.cs        joins the engine and the DAOs; one action at a time (lock)
│   ├── ReportService.cs           gathers the PDF report's data (usage, processes, packages, events)
│   ├── ReportDocument.cs          the PDF layout (QuestPDF)
│   └── Errors.cs                  NotFoundException (404), NotRootException (503)
├── Dao/                           DAO pattern, plain ADO.NET (Npgsql), parameterized SQL
│   ├── IContainerDao.cs / ContainerDao.cs
│   └── IEventDao.cs / EventDao.cs
├── Models/                        ContainerRecord, ContainerEvent, request bodies
├── Data/
│   ├── schema.sql                 tables, applied at startup (IF NOT EXISTS)
│   └── SchemaInitializer.cs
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

- `containers`: id (12 hex), hostname, memory, cpu_percent, max_pids, ip
  (unique, reserved at creation), status (`created` / `running` / `stopped`),
  created_at, updated_at, started_at, stopped_at.
- `container_events`: id, container_id (FK, deleted with the container),
  type, message, created_at. Indexes: `(container_id, id)`, `(type, id)` and a
  trigram index on `message` (pg_trgm) for the Logs search.

The status in the DB is checked against the system (the cgroup's process list)
on every read, so after a reboot or a crash it becomes `stopped` by itself and
a `status_changed` event is logged.

## Endpoints

Base URL `http://localhost:5014`. JSON in camelCase. OpenAPI document at
`/openapi/v1.json`.

| Method | Path | Body | Result |
| --- | --- | --- | --- |
| GET | `/api/health` | | `{ status, root }` |
| GET | `/api/containers` | | list of containers |
| GET | `/api/containers/{id}` | | one container |
| POST | `/api/containers` | `{ hostname?, memory?, cpuPercent?, maxPids?, ip? }` | 201, status `created` (nothing runs yet) |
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
404 unknown id, 409 wrong state (e.g. start a running container) or IP taken,
503 not running as root, 500 a script or the DB failed (`detail` has the
script's error).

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
- Browsers don't apply CORS to WebSockets, so the API checks the `Origin`
  header against `Cors:Origins` itself (403 otherwise). Without that, any web
  page open in the browser could get a root shell.

How it runs: `Container.OpenShell()` opens the pty's master, then starts
`bash -c 'exec env -i ... setsid --ctty bash shell.sh <id> <>/dev/pts/N'`,
so .NET never forks, like the rest of the engine (`shell.sh` is unchanged).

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
in `appsettings.json`.

## Known limitations

- Stop is SIGKILL (engine behaviour).
- One action at a time for all containers (a single lock). Fine for a small
  engine; each action takes about a second.
- The hostname and IP can't change after creation.
- The engine's own limits apply: one image (alpine), fixed command, no port
  publishing, at most 253 containers.
