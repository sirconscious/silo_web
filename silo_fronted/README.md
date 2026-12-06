# Silo web UI

Next.js + [shadcn/ui](https://ui.shadcn.com) interface for the Silo API
(`../Silo.Api`). It lists containers, creates them, starts, stops and deletes
them, edits their limits, shows each container's details and event log, and
opens a web shell into running containers.

A running container's page has a **Packages** card: one-click installs of
common tools missing from BusyBox (bash, curl, htop, vim, git, python3,
iproute2...), a search of the Alpine repositories, the installed packages
(with Remove), and apk's output.

The **Monitor** page (`/monitor`) shows live usage, refreshed every second, a
bit like btop: host CPU and memory, a card per container (CPU, memory and
processes against their limits, network speed, a CPU sparkline), and for the
selected container charts of the last minute (CPU, memory split into
processes and cache, network, process count, each with its limit) and a
process list like `top`.

The **Logs** page (`/logs`) lists the events of every container, newest
first, paged by the API (Newer / Older / first / last, 25–200 rows). Filter by
container, type, dates and text; the filters and the page are in the URL.
**Export CSV** downloads every event matching the filters.

**Export PDF** (on the containers page and on each container's page)
downloads a report built by the API: settings, status, live usage against the
limits, top processes, installed packages and recent events.

The **Shell** button opens a terminal in a floating window: drag its title bar
to move it, drag the bottom-right corner to resize it. The pop-out button moves
the shell to its own browser window (`/containers/<id>/shell`), which fills the
window and offers Reconnect after `exit`.

## Run

1. Start the API as root (start/stop/delete need it):

   ```bash
   cd ../publish && sudo ./Silo.Api
   ```

2. Start the UI:

   ```bash
   npm install
   npm run dev
   ```

   Open http://localhost:3000. The API must allow this origin (CORS
   `Cors:Origins` in `Silo.Api/appsettings.json`, `http://localhost:3000` by default).

The API URL defaults to `http://localhost:5014`. To change it, set
`NEXT_PUBLIC_SILO_API_URL` (for example in `.env.local`).

## Structure

```
app/
├── layout.tsx                 collapsible sidebar + top bar, toaster
├── page.tsx                   container list
├── containers/[id]/page.tsx   container details + event log
├── containers/[id]/shell/     the shell alone, in its own browser window
├── monitor/page.tsx           live usage (?id= selects a container)
└── logs/page.tsx              events of every container (filters + page in the URL)
components/
├── container-list.tsx         table, polls the API every 3 s
├── container-details.tsx      overview card + event log, polls every 3 s
├── container-actions.tsx      Start / Stop, Limits, Delete (with confirmation)
├── create-container-dialog.tsx
├── limits-dialog.tsx          sends only the changed limits
├── packages-card.tsx          install / search / remove Alpine packages (apk)
├── export-pdf-button.tsx      downloads the PDF report (all containers or one)
├── status-badge.tsx
├── app-sidebar.tsx            shadcn Sidebar (collapses to icons, Ctrl/Cmd+B): pages + containers
├── api-status.tsx             sidebar footer: health check every 10 s (online / not root / unreachable)
├── web-terminal.tsx           xterm.js terminal on the shell WebSocket
├── shell-window.tsx           Shell button + movable, resizable terminal window
├── shell-page.tsx             full-window shell (pop-out)
└── ui/                        shadcn/ui components (generated, base-nova style)
components/monitor/            Monitor page: cards, meters, charts (shadcn chart / recharts),
                               process list; history.ts keeps the last 60 s per container
components/logs/logs-page.tsx  Logs page: filters, table, shadcn Pagination, Export CSV
hooks/use-poll.ts              load + refresh while the tab is visible
lib/
├── api.ts                     typed client, turns problem details into ApiError
├── toast.ts                   error toasts: "<action> failed (status): title" + detail
├── shell.ts                   pop-out window, shell error toasts
└── format.ts                  dates
```

Everything talks to the API from the browser (client components); there are
no Next.js API routes.

## Not done yet

- Polling, not push: the list refreshes every 3 seconds.
