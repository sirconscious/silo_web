# silo_Agent

An AI assistant for Silo: the owner (or a co-owner) of a group manages the
group's containers in plain words from the web UI's **Assistant** page.
"Which container uses the most memory?", "create a container named web with
128M and install curl", "stop everything that's idle", "invite ana@example.com
as supervisor".

Python, [FastAPI](https://fastapi.tiangolo.com), [LangGraph](https://langchain-ai.github.io/langgraph/)
and an OpenAI model (`gpt-5.6-luna` by default, configurable).

## How it works

```
browser (Assistant page) ──cookie──▶ silo_Agent :5015 ──same cookie──▶ Silo.Api :5014
          ▲      SSE: tokens, tool steps, confirmations         │
          └──────────────────────────────────────────────────────┘
                         LangGraph: agent ⇄ tools, checkpoints in Postgres (schema "agent")
```

- **It acts as the logged-in user.** The browser sends Silo's login cookie
  (`silo_auth`) to the agent too (cookies are per host, not per port). The
  agent checks it with `GET /api/auth/me` and forwards it on every API call.
  The agent has no credentials of its own, so it can never do more than the
  user could in the UI: same groups, same role, same quotas. The API checks
  every call again.
- **One group at a time.** The page uses the group chosen in the sidebar. The
  tools are built per request for that group only: a container is looked up
  in the group's own list, so another group's container can't be reached
  even by id.
- **Tools follow the role** (`Services/Auth/GroupRoles.cs`):

  | Role | Tools |
  | --- | --- |
  | Supervisor | read-only: group info, containers, usage, events, logs search, packages list/search, PDF report link |
  | Co-owner | + create, start, stop, delete, limits, install / remove packages |
  | Owner | + members and invites: list, invite, revoke, change role (incl. transfer ownership), kick, block, unblock |

  A site admin gets the owner's tools in any group they pick.
- **Confirmations.** Stop, delete, lowering a limit, removing a package,
  inviting someone (it sends an email), revoking an invite and every member
  change pause the run with a LangGraph `interrupt()`. The page shows the
  action with **Approve** / **Reject**; nothing happens until the user
  approves. Creating, starting, raising limits and installing packages run
  directly.
- **No shell.** The agent can't run arbitrary commands in a container. A
  possible addition: a `run_command` tool that always asks for confirmation,
  shows the exact command, and runs it through the existing web shell
  endpoint with a timeout and an output limit.
- **Memory.** Each conversation is a LangGraph thread
  `u<userId>:g<groupId>:<conversation>`, saved by the Postgres checkpointer in
  its own schema (`agent`) of the API's database. The user and group come
  from the API, not from the browser, so nobody can open someone else's
  thread. The login cookie is never stored (it lives only in the request's
  tool closures). **New conversation** deletes the old thread.
- **Streaming.** `POST /api/agent/chat` answers with Server-Sent Events:
  `token`, `tool_call`, `tool_result`, `confirm`, `error`, `done`. The run
  happens in a background task, so an approved action still finishes (and
  shows up in the history) if the page is closed.
- **CSRF.** POST and DELETE must come from an origin in `AGENT_ORIGINS`
  (the web UI), like the API's own check.

## Structure

```
silo_Agent/
├── pyproject.toml, uv.lock      dependencies (uv)
├── .env.example                 settings; copy to .env (gitignored)
└── silo_agent/
    ├── config.py                settings from the environment / .env
    ├── silo_client.py           async client for Silo.Api that forwards the user's cookie
    ├── tools.py                 the tools, per role, scoped to one group; confirm() = interrupt
    ├── graph.py                 LangGraph: model node ⇄ ToolNode, system prompt
    └── app.py                   FastAPI: session, history, chat (SSE), CORS + Origin check
```

## Endpoints

| Method | Path | |
| --- | --- | --- |
| GET | `/api/agent/status` | model name, whether the key is set and the model is available |
| GET | `/api/agent/session?groupId=` | the user's role in the group and the tools they get |
| GET | `/api/agent/history?groupId=&conversation=` | the conversation and a pending confirmation |
| POST | `/api/agent/chat` | `{ groupId, conversation, message }` or `{ groupId, conversation, resume: { id, approved } }` → SSE |
| DELETE | `/api/agent/history?groupId=&conversation=` | forgets the conversation |

## Run

1. Put your OpenAI key in `silo_Agent/.env` (copy `.env.example` first if it
   doesn't exist). The file is gitignored; never commit the key.

   ```
   OPENAI_API_KEY=sk-...
   OPENAI_MODEL=gpt-5.6-luna
   AGENT_DATABASE_URL=postgresql://silo:<password>@localhost:5433/mydb
   ```

2. Start it (needs [uv](https://docs.astral.sh/uv/); no sudo):

   ```bash
   cd silo_Agent
   uv sync
   uv run python -m silo_agent
   ```

   It listens on `http://127.0.0.1:5015`, creates the `agent` schema and its
   tables at the first start, and checks that the model exists for your key.
   If it doesn't, the log and the Assistant page say so; the model is never
   swapped silently. Change `OPENAI_MODEL` and restart.

3. The Silo API (`:5014`) and the web UI (`:3000`) run as usual. The UI finds
   the agent at `http://localhost:5015`; change it with
   `NEXT_PUBLIC_SILO_AGENT_URL` in `silo_fronted/.env.local`.

Settings (`.env` or environment): `OPENAI_MODEL`, `OPENAI_REASONING_EFFORT`
(optional), `OPENAI_USE_RESPONSES_API` (default `true`: `gpt-5.6-luna` refuses tools
with reasoning on `/v1/chat/completions`), `SILO_API_URL`, `SILO_PUBLIC_API_URL` (report links for the
browser), `AGENT_DATABASE_URL`, `AGENT_DB_SCHEMA`, `AGENT_ORIGINS`,
`AGENT_HOST`, `AGENT_PORT`, `AGENT_MAX_STEPS` (model + tool steps per message,
default 30), `AGENT_MAX_MESSAGE_CHARS`.

## Known limitations

- One run at a time per conversation (a second message gets 409 until the
  first is done). Several conversations and users run in parallel.
- The model sees tool results, which include container names, IPs, process
  command lines, log messages and member emails of the group. They are sent
  to OpenAI.
- Start, stop, delete and packages need the Silo API running as root, as in
  the UI; otherwise the tool reports the API's 503.
- Lowering a running container's memory limit below what it uses can get its
  processes killed: that's why it asks first.
