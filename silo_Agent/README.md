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
- **The same scope as the UI.** The page uses the group chosen in the
  sidebar. The tools are built per request for that group only: a container
  is looked up in the group's own list, so another group's container can't be
  reached even by id. Site admins also get the **All groups** view (every
  group's containers, as in the UI); for anyone else it is refused (403).
- **The same permissions as the user.** The tools given to the model are
  the user's permissions in that group (`Services/Auth/GroupRoles.cs`), as
  the API reports them, plus their site role:

  | User | Tools |
  | --- | --- |
  | Everyone | their account: my groups, my invitations (accept / decline), create a group |
  | Supervisor | + read-only: group info, containers, usage, events, logs search, packages list/search, PDF report link; leave the group |
  | Co-owner | + create, start, stop, delete, limits, install / remove packages; leave the group |
  | Owner | + members and invites (list, invite, revoke, change role incl. transfer ownership, kick, block, unblock), rename / delete the group |
  | Site admin | everything above in every group, the All groups view, and administration: users (role, disable, delete, reset two-factor), group approval / rejection / suspension, quotas, adding a member without an invite |

  A tool the role doesn't allow isn't given to the model at all, and if one
  were, the API would still refuse it (tested by forcing every tool on a
  supervisor and a co-owner: 403 for each). Not offered on purpose: the
  user's own password and two-factor settings, and running commands in a
  container (the shell).
- **Confirmations.** Stop, delete, lowering a limit, removing a package,
  inviting someone (it sends an email), revoking an invite, every member
  change, answering an invitation, leaving or deleting a group, and every
  admin change (accounts, group status, quotas) pause the run with a LangGraph `interrupt()`. The page shows the
  action with **Approve** / **Reject**; nothing happens until the user
  approves. Creating, starting, raising limits and installing packages run
  directly.
- **No shell.** The agent can't run arbitrary commands in a container. A
  possible addition: a `run_command` tool that always asks for confirmation,
  shows the exact command, and runs it through the existing web shell
  endpoint with a timeout and an output limit.
- **Memory.** Each conversation is a LangGraph thread
  `u<userId>:g<groupId or all>:<conversation>`, saved by the Postgres checkpointer in
  its own schema (`agent`) of the API's database. The user and group come
  from the API, not from the browser, so nobody can open someone else's
  thread. The login cookie is never stored (it lives only in the request's
  tool closures). **New conversation** deletes the old thread.
- **Streaming.** `POST /api/agent/chat` answers with Server-Sent Events:
  `token`, `tool_call`, `tool_result`, `confirm`, `error`, `done`. The run
  happens in a background task, so an approved action still finishes (and
  shows up in the history) if the page is closed.
- **Voice.** The Assistant page has a microphone button. The browser
  records (MediaRecorder) and sends the audio to the agent, which transcribes
  it with OpenAI `gpt-transcribe` (the language is detected: Darija, Arabic,
  French, English...). The transcript is shown in the chat and sent as a
  normal message, so roles, tools and Approve / Reject are exactly the same
  as typing; an approval is still a click. The reply to a spoken message is
  read aloud in its own language: the agent streams it from
  `gpt-realtime-2.1-mini` (Realtime API, told to read the text verbatim)
  and the page plays it as it arrives (about 1 s to the first sound).
  Markdown, code blocks and links are not read, and long replies stop at a
  sentence after `AGENT_MAX_SPEECH_CHARS`. **AI voice on / Voice muted** in
  the header turns the playback off (remembered in the browser). The OpenAI
  key never reaches the browser; only logged-in users can call the voice
  endpoints. The Speech API models (`gpt-4o-mini-tts`, `tts-1`) shut down on
  2027-01-06, which is why the Realtime model is the default; setting
  `OPENAI_TTS_MODEL=gpt-4o-mini-tts` uses `/v1/audio/speech` instead.
  The microphone works only on `localhost` or https.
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
    ├── voice.py                 speech to text (gpt-transcribe), text to speech (Realtime / Speech API)
    └── app.py                   FastAPI: session, history, chat (SSE), CORS + Origin check
```

## Endpoints

| Method | Path | |
| --- | --- | --- |
| GET | `/api/agent/status` | model name, whether the key is set and the model is available |
| GET | `/api/agent/session?groupId=` | the user's role in the group and the tools they get (no `groupId`: All groups, admins only) |
| GET | `/api/agent/history?groupId=&conversation=` | the conversation and a pending confirmation |
| POST | `/api/agent/chat` | `{ groupId, conversation, message }` or `{ groupId, conversation, resume: { id, approved } }` → SSE |
| DELETE | `/api/agent/history?groupId=&conversation=` | forgets the conversation |
| POST | `/api/agent/voice/transcribe` | body: the recording (`Content-Type: audio/webm`, `audio/ogg`, `audio/mp4`...) → `{ text, languages }` |
| POST | `/api/agent/voice/speak` | `{ text }` → the text read aloud, streamed as 16-bit mono PCM at 24 kHz (`X-Audio-Format`) |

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
default 30), `AGENT_MAX_MESSAGE_CHARS`. Voice: `AGENT_VOICE` (default `true`),
`OPENAI_STT_MODEL` (default `gpt-transcribe`), `OPENAI_TTS_MODEL` (default
`gpt-realtime-2.1-mini`), `OPENAI_TTS_VOICE` (default `marin`),
`OPENAI_TTS_REASONING_EFFORT` (default `minimal`, Realtime models only),
`AGENT_MAX_AUDIO_BYTES` (default 10 MB), `AGENT_MAX_SPEECH_CHARS` (default 1500).

## Known limitations

- One run at a time per conversation (a second message gets 409 until the
  first is done). Several conversations and users run in parallel.
- Voice: the recording and the reply text are sent to OpenAI too. When the
  assistant stops for a confirmation, the card is not read aloud: look at
  the screen to approve or reject. Transcription of short Darija phrases
  can mishear a word; the transcript is shown so you can see what was sent.
- The model sees tool results, which include container names, IPs, process
  command lines, log messages and member emails of the group. They are sent
  to OpenAI.
- Start, stop, delete and packages need the Silo API running as root, as in
  the UI; otherwise the tool reports the API's 503.
- Lowering a running container's memory limit below what it uses can get its
  processes killed: that's why it asks first.
