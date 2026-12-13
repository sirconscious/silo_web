# silo_web

Web stack for [Silo](https://github.com/sirconscious/Silo-2), a tiny Linux
container engine (Alpine containers with cgroup limits, network namespaces and
a shared bridge). This repo turns the engine into a multi-user platform:

| Part | What it is | Port |
| --- | --- | --- |
| [`Silo.Api`](Silo.Api/README.md) | ASP.NET Core API around a vendored copy of the engine (`Silo.Api/Engine`). Containers, lifecycle, limits, packages (apk), web shell, live stats, logs + CSV, PDF reports; accounts, groups (tenants) with roles, invites (email + QR), two-factor login, site admin, quotas, network isolation between groups. Postgres via ADO.NET (DAO pattern). | 5014 |
| [`silo_fronted`](silo_fronted/README.md) | Next.js + shadcn/ui web interface for all of the above, with a collapsible sidebar, a monitor, a logs page, a floating terminal and an **Assistant** page. | 3000 |
| [`silo_Agent`](silo_Agent/README.md) | AI assistant (Python, FastAPI, LangGraph, OpenAI `gpt-5.6-luna`). Manages containers, members and (for admins) the site in plain words, acting as the logged-in user with exactly their permissions; destructive actions wait for Approve / Reject. Talk to it with the mic button: it transcribes any language and reads the reply aloud. | 5015 |

```
browser ──▶ silo_fronted (:3000)
   │  login cookie (silo_auth)
   ├──────────────▶ Silo.Api (:5014, root) ──▶ engine scripts (cgroups, netns, nftables)
   │                      │
   └──▶ silo_Agent (:5015) ──(same cookie)──▶ Silo.Api        Postgres (:5433)
              └── OpenAI                                       ▲ API tables, agent schema
```

## Requirements

- Linux with cgroups v2, `nft`, and root (sudo) for the API: the engine creates
  cgroups, namespaces and network interfaces.
- The Alpine root filesystem, made once from the Silo-2 repo:
  `sudo bash scripts/setup-alpine.sh`.
- Docker (for Postgres), the .NET SDK (to publish the API), Node.js + npm (web UI),
  [uv](https://docs.astral.sh/uv/) (the agent).

## Run everything

1. **Postgres** (17, on port 5433):

   ```bash
   docker run -d --name my-postgres -p 5433:5432 \
     -e POSTGRES_USER=silo -e POSTGRES_PASSWORD=<password> -e POSTGRES_DB=mydb postgres:17
   ```

   Put the same password in `Silo.Api/appsettings.json` (`ConnectionStrings:Silo`)
   or the env var `ConnectionStrings__Silo`. The API creates its tables at startup.

2. **API** (as root; publish self-contained because root's PATH has no `dotnet`):

   ```bash
   cd Silo.Api
   DOTNET_ROOT=~/.dotnet ~/.dotnet/dotnet publish -c Release -r linux-x64 --self-contained -o ../publish
   cd ../publish && sudo ./Silo.Api
   ```

   Optional, for invitation emails: `cd Silo.Api && dotnet user-secrets set "Resend:ApiKey" "re_..."`
   (without a key, emails are written to the API's log).

3. **Web UI**:

   ```bash
   cd silo_fronted
   npm install
   npm run dev
   ```

   Open http://localhost:3000 and sign up, then make yourself site admin (no sudo):

   ```bash
   cd publish && ./Silo.Api make-admin you@example.com
   ```

4. **Agent** (optional): put your OpenAI key in `silo_Agent/.env` (copy
   `silo_Agent/.env.example`; `.env` files are gitignored), then:

   ```bash
   cd silo_Agent
   uv sync
   uv run python -m silo_agent
   ```

   The Assistant page in the sidebar talks to it.

Details, endpoints, design choices and limitations are in each part's README:
[API](Silo.Api/README.md) · [web UI](silo_fronted/README.md) · [agent](silo_Agent/README.md).

## Roles in a group

| Role | Sees containers, monitor, logs, reports | Operates containers | Shell | Members, invites | Group settings |
| --- | --- | --- | --- | --- | --- |
| Owner | yes | yes | yes | yes | yes |
| Co-owner | yes | yes | yes | no | no |
| Supervisor | yes | no | no | no | no |

Site admins can do everything in every group, approve new groups and set quotas.
The assistant follows the same rules: it acts as the logged-in user.

## Secrets

Never committed: the OpenAI key (`silo_Agent/.env`), the Resend key
(user-secrets), the JWT and Data Protection keys (generated into Postgres at the
first start). Every `.env` file is ignored by `.gitignore`.
