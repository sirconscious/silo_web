# Silo web UI

Next.js + [shadcn/ui](https://ui.shadcn.com) interface for the Silo API
(`../Silo.Api`). It lists containers, creates them, starts, stops and deletes
them, edits their limits, shows each container's details and event log, and
opens a web shell into running containers.

**Accounts and groups.** Everyone logs in (`/login`, `/signup`). Containers,
the monitor and the logs belong to a **group**; the switcher at the top of the
sidebar picks the current one (site admins also get **All groups**). The
pages show only what the user's role allows: a supervisor sees everything but
gets no create, start, stop, limits, packages or shell buttons.

- **Groups** (`/groups`): create a group (it waits for an admin's approval
  before containers can be created), and for each group its members (change
  role, kick, block, transfer ownership), invitations (invite by email, revoke),
  edit, leave or delete. After inviting, a dialog shows the invitation link
  and its QR code (copy the link, download the PNG), to share it without email;
  **Link / QR** on a pending invitation makes a new one.
- **Notifications** (`/notifications`): pending invitations, with Accept and
  Decline; the sidebar shows how many. The link in the invitation email opens
  `/invites/<token>`, which asks to log in or sign up first if needed.
- **Account** (`/account`): name, password, and **two-factor login**: scan a
  QR code with an authenticator app, confirm with a code, save the 10 recovery
  codes; then the login page asks for the 6-digit code (shadcn InputOTP) after
  the password, or a recovery code.
- **Administration** (admins only): **Users** (`/admin/users`: role, disable,
  delete, reset someone's two-factor login) and **All groups** (`/admin/groups`: approve, reject, suspend,
  reactivate, quotas; the sidebar shows how many are pending).

How the admin account is created, the roles and the quotas are described in
[`Silo.Api/README.md`](../Silo.Api/README.md#accounts-groups-and-roles).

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

The **Assistant** page (`/assistant`) is a chat with the AI agent
([`../silo_Agent`](../silo_Agent/README.md)) about the current group: replies
stream in, each tool the agent uses shows as a step you can expand, and
stopping, deleting, lowering limits, removing packages and member changes show
an **Approve / Reject** card first. The agent acts with your login and role
(read-only for supervisors). **New conversation** starts over. The agent's URL
defaults to `http://localhost:5015` (`NEXT_PUBLIC_SILO_AGENT_URL`).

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

   Open http://localhost:3000 and sign up. The first admin is made with
   `./Silo.Api make-admin <email>` in `publish/` (see the API's README). The API must allow this origin (CORS
   `Cors:Origins` in `Silo.Api/appsettings.json`, `http://localhost:3000` by default).

The API URL defaults to `http://localhost:5014`. To change it, set
`NEXT_PUBLIC_SILO_API_URL` (for example in `.env.local`).

## Structure

```
proxy.ts                       no login cookie: redirect to /login?next=<page>
app/
├── layout.tsx                 toaster, tooltips
├── (auth)/                    login and signup (no sidebar)
└── (app)/                     everything behind the login, inside the sidebar layout
    ├── layout.tsx             SessionProvider + sidebar + top bar
    ├── page.tsx               container list of the current group
    ├── containers/[id]/page.tsx   container details + event log
    ├── containers/[id]/shell/     the shell alone, in its own browser window
    ├── monitor/page.tsx       live usage (?id= selects a container)
    ├── logs/page.tsx          events (filters + page in the URL)
    ├── assistant/page.tsx     chat with the AI agent (silo_Agent)
    ├── groups/, groups/[id]/  my groups, one group's members and invites
    ├── notifications/         pending invitations
    ├── invites/[token]/       the page the invitation email links to
    ├── account/
    └── admin/users/, admin/groups/
components/
├── session-provider.tsx       useSession(): user, groups, invites, current group, can(permission)
├── app-shell.tsx              sidebar + top bar; pages remount when the group changes
├── auth/auth-form.tsx         login / signup form (only same-site ?next= redirects)
├── groups/                    groups page, group page, create dialog, status badge, notices
├── admin/                     users page, groups page, approve/reject/suspend, quota dialog
├── notifications-page.tsx, invite-link-page.tsx, account-page.tsx
├── two-factor-card.tsx        Account page: turn two-factor on/off, recovery codes
├── auth/two-factor-code.tsx   6-digit code (InputOTP) or recovery code form
├── qr-share.tsx               QR code + link with Copy and Download
├── container-list.tsx         table, polls the API every 3 s
├── container-details.tsx      overview card + event log, polls every 3 s
├── container-actions.tsx      Start / Stop, Limits, Delete (with confirmation)
├── create-container-dialog.tsx
├── limits-dialog.tsx          sends only the changed limits
├── packages-card.tsx          install / search / remove Alpine packages (apk)
├── export-pdf-button.tsx      downloads the PDF report (all containers or one)
├── status-badge.tsx
├── app-sidebar.tsx            shadcn Sidebar (collapses to icons, Ctrl/Cmd+B): group switcher, pages, user menu
├── api-status.tsx             sidebar footer: health check every 10 s (online / not root / unreachable)
├── web-terminal.tsx           xterm.js terminal on the shell WebSocket
├── shell-window.tsx           Shell button + movable, resizable terminal window
├── shell-page.tsx             full-window shell (pop-out)
└── ui/                        shadcn/ui components (generated, base-nova style)
components/monitor/            Monitor page: cards, meters, charts (shadcn chart / recharts),
                               process list; history.ts keeps the last 60 s per container
components/logs/logs-page.tsx  Logs page: filters, table, shadcn Pagination, Export CSV
components/assistant/assistant-page.tsx  Assistant page: streamed chat, tool steps, Approve / Reject
hooks/use-poll.ts              load + refresh while the tab is visible
lib/
├── api.ts                     typed client (sends the login cookie), turns problem details
│                              into ApiError; a 401 sends the user to the login page
├── toast.ts                   error toasts: "<action> failed (status): title" + detail
├── shell.ts                   pop-out window, shell error toasts
├── agent.ts                   client for silo_Agent: session, history, chat (SSE over fetch)
└── format.ts                  dates
```

Everything talks to the API (and the agent) from the browser (client
components); there are no Next.js API routes.

## Not done yet

- Polling, not push: the list refreshes every 3 seconds, the session (groups,
  invitations) every 20 seconds and on every page change.
- In `next dev`, the Next.js dev badge sits on top of the user menu at the
  bottom of the sidebar; collapse the badge, or open the menu from its top half.
