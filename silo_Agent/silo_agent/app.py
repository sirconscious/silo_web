"""HTTP API of the agent (FastAPI), used by the web UI's Assistant page.

    GET    /api/agent/status                     model and key status (no login needed)
    GET    /api/agent/session?groupId=           who, role, tools available in that group
    GET    /api/agent/history?groupId=&conversation=   messages of a conversation + pending confirmation
    POST   /api/agent/chat                       { groupId, conversation, message } or
                                                 { groupId, conversation, resume: { id, approved } }
                                                 -> Server-Sent Events (see `stream_run`)
    DELETE /api/agent/history?groupId=&conversation=   forgets a conversation
    POST   /api/agent/voice/transcribe            body: the recorded audio -> { text, languages }
    POST   /api/agent/voice/speak                 { text } -> the text read aloud (PCM 16-bit, 24 kHz, streamed)

Auth: the browser sends Silo's login cookie (silo_auth) to this server too
(cookies are per host, not per port). The agent checks it with the Silo API
(/api/auth/me) and forwards it on every call, so it acts as that user and
nothing more. Requests that change something must come from an allowed
Origin (the web UI), like the Silo API's own CSRF check.
"""

from __future__ import annotations

import asyncio
import json
import logging
import os
import re
from contextlib import asynccontextmanager
from typing import Any, AsyncIterator

import httpx
from fastapi import FastAPI, HTTPException, Query, Request
from fastapi.middleware.cors import CORSMiddleware
from fastapi.responses import JSONResponse, StreamingResponse
from langchain_core.messages import AIMessage, HumanMessage, ToolMessage
from langgraph.checkpoint.postgres.aio import AsyncPostgresSaver
from langgraph.graph import END, START, MessagesState, StateGraph
from langgraph.types import Command
from psycopg import AsyncConnection
from psycopg.rows import dict_row
from psycopg_pool import AsyncConnectionPool
from pydantic import BaseModel, Field

from .config import settings
from .graph import build_graph
from .silo_client import AUTH_COOKIE, SiloApiError, SiloClient
from .tools import GroupContext, build_tools
from . import voice

log = logging.getLogger("silo_agent")
logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s: %(message)s")

CONVERSATION_RE = re.compile(r"^[A-Za-z0-9_-]{1,64}$")
SCHEMA_RE = re.compile(r"^[a-z_][a-z0-9_]{0,62}$")


class State:
    http: httpx.AsyncClient
    pool: AsyncConnectionPool
    checkpointer: AsyncPostgresSaver
    model_status: dict[str, Any] = {}
    locks: dict[str, asyncio.Lock] = {}
    tasks: set[asyncio.Task] = set()


state = State()


async def check_model() -> dict[str, Any]:
    """Asks OpenAI whether the configured model exists for this key (it's not swapped if not)."""
    status: dict[str, Any] = {"model": settings.openai_model, "keySet": bool(os.getenv("OPENAI_API_KEY"))}
    if not status["keySet"]:
        status.update(ok=False, error="OPENAI_API_KEY is not set (put it in silo_Agent/.env)")
        return status
    from openai import AsyncOpenAI, OpenAIError

    try:
        async with AsyncOpenAI() as client:
            await client.models.retrieve(settings.openai_model)
        status.update(ok=True, error=None)
    except OpenAIError as e:
        status.update(ok=False, error=f"{type(e).__name__}: {getattr(e, 'message', None) or e}")
    return status


@asynccontextmanager
async def lifespan(app: FastAPI):
    if not SCHEMA_RE.match(settings.db_schema):
        raise RuntimeError(f"AGENT_DB_SCHEMA '{settings.db_schema}' is not a plain identifier")
    async with await AsyncConnection.connect(settings.database_url, autocommit=True) as conn:
        await conn.execute(f'CREATE SCHEMA IF NOT EXISTS "{settings.db_schema}"')
    state.pool = AsyncConnectionPool(
        settings.database_url,
        min_size=1,
        max_size=10,
        open=False,
        kwargs={
            "autocommit": True,
            "prepare_threshold": 0,
            "row_factory": dict_row,
            "options": f"-c search_path={settings.db_schema}",
        },
    )
    await state.pool.open()
    state.checkpointer = AsyncPostgresSaver(state.pool)  # type: ignore[arg-type]
    await state.checkpointer.setup()
    state.http = httpx.AsyncClient()
    state.model_status = await check_model()
    if state.model_status["ok"]:
        log.info("Model %s is available", settings.openai_model)
    else:
        log.warning("Model check failed for %s: %s", settings.openai_model, state.model_status["error"])
    yield
    for t in list(state.tasks):
        t.cancel()
    await state.http.aclose()
    await state.pool.close()


app = FastAPI(title="Silo agent", lifespan=lifespan)
app.add_middleware(
    CORSMiddleware,
    allow_origins=settings.origins,
    allow_credentials=True,
    allow_methods=["GET", "POST", "DELETE"],
    allow_headers=["Content-Type"],
    expose_headers=["X-Audio-Format"],
)


@app.middleware("http")
async def csrf_guard(request: Request, call_next):
    # Unsafe requests must come from the web UI. Browsers always send Origin on
    # a cross-origin POST, so a missing one is refused too.
    if request.method not in ("GET", "HEAD", "OPTIONS"):
        origin = (request.headers.get("origin") or "").rstrip("/")
        if origin not in settings.origins:
            return JSONResponse({"title": "Forbidden", "detail": f"origin '{origin}' is not allowed"}, status_code=403)
    return await call_next(request)


# --- request context ---------------------------------------------------------


ALL_PERMISSIONS = {"view", "operate", "shell", "manageMembers", "manageGroup"}


async def load_context(request: Request, group_id: int | None) -> tuple[SiloClient, GroupContext]:
    """Who is asking and what they may do, as the Silo API says. group_id None = every group (admins)."""
    token = request.cookies.get(AUTH_COOKIE)
    if not token:
        raise HTTPException(401, "Not logged in")
    api = SiloClient(settings.silo_api_url, token, state.http)
    try:
        user = await api.get("/api/auth/me")
        group = await api.get(f"/api/groups/{group_id}") if group_id is not None else None
    except SiloApiError as e:
        if e.status in (401, 403, 404):
            raise HTTPException(e.status, e.title if e.status != 404 else "No such group") from e
        raise HTTPException(502, f"Silo API: {e}") from e
    if group is None:
        # The "All groups" view exists only for site admins, as in the UI and the API.
        if user.get("role") != "admin":
            raise HTTPException(403, "Pick a group: only site administrators can use the all-groups view")
        permissions = set(ALL_PERMISSIONS)
    else:
        permissions = set(group.get("permissions") or [])
    if "view" not in permissions:
        raise HTTPException(403, "You can't see this group's containers")
    return api, GroupContext(user=user, group=group, permissions=permissions, public_api_url=settings.silo_public_api_url)


def thread_id(ctx: GroupContext, conversation: str) -> str:
    if not CONVERSATION_RE.match(conversation):
        raise HTTPException(400, "Bad conversation id")
    # The user and group come from the API, not the browser: nobody can read another's thread.
    return f"u{ctx.user['id']}:g{ctx.group_id if ctx.group_id is not None else 'all'}:{conversation}"


def reading_graph():
    """Same channels and node names as the agent, without a model: for reading a thread's state."""

    async def noop(_: MessagesState) -> dict[str, Any]:
        return {}

    b = StateGraph(MessagesState)
    b.add_node("agent", noop)
    b.add_node("tools", noop)
    b.add_edge(START, "agent")
    b.add_edge("agent", END)
    return b.compile(checkpointer=state.checkpointer)


def text_of(content: Any) -> str:
    if isinstance(content, str):
        return content
    if isinstance(content, list):
        return "".join(
            b if isinstance(b, str) else (b.get("text", "") if b.get("type") in ("text", "output_text") else "")
            for b in content
        )
    return ""


def clip(text: str, limit: int = 4000) -> str:
    return text if len(text) <= limit else text[:limit] + f"\n… ({len(text) - limit} more characters)"


def pending_confirmations(snapshot) -> list[dict[str, Any]]:
    return [{"id": i.id, **(i.value if isinstance(i.value, dict) else {"summary": str(i.value)})} for i in snapshot.interrupts]


def messages_for_ui(messages: list[Any]) -> list[dict[str, Any]]:
    """The thread as the UI shows it: user and assistant texts, and tool steps with their results."""
    results = {m.tool_call_id: m for m in messages if isinstance(m, ToolMessage)}
    out: list[dict[str, Any]] = []
    for m in messages:
        if isinstance(m, HumanMessage):
            out.append({"role": "user", "text": text_of(m.content)})
        elif isinstance(m, AIMessage):
            text = text_of(m.content)
            if text:
                out.append({"role": "assistant", "text": text})
            for tc in m.tool_calls:
                r = results.get(tc["id"])
                out.append({
                    "role": "tool",
                    "id": tc["id"],
                    "name": tc["name"],
                    "args": tc["args"],
                    "result": clip(text_of(r.content)) if r else None,
                    "status": ("error" if r.status == "error" else "done") if r else "pending",
                })
    return out


# --- endpoints ---------------------------------------------------------------


def voice_status() -> dict[str, Any]:
    return {
        "enabled": settings.voice_enabled and bool(os.getenv("OPENAI_API_KEY")),
        "sttModel": settings.stt_model,
        "ttsModel": settings.tts_model,
        "voice": settings.tts_voice,
        "maxAudioBytes": settings.max_audio_bytes,
    }


@app.get("/api/agent/status")
async def status():
    return {**state.model_status, "maxMessageChars": settings.max_message_chars, "voice": voice_status()}


@app.post("/api/agent/status/recheck")
async def recheck():
    state.model_status = await check_model()
    return state.model_status


@app.get("/api/agent/session")
async def session(request: Request, groupId: int | None = Query(None)):
    api, ctx = await load_context(request, groupId)
    tools = build_tools(api, ctx)
    return {
        "user": {"id": ctx.user["id"], "name": ctx.user["name"]},
        "group": (
            {"id": ctx.group_id, "name": ctx.group["name"], "status": ctx.group["status"], "role": ctx.group.get("myRole")}
            if ctx.group
            else {"id": None, "name": "All groups", "status": "active", "role": "admin"}
        ),
        "siteRole": ctx.user.get("role"),
        "permissions": sorted(ctx.permissions),
        "readOnly": "operate" not in ctx.permissions,
        "tools": [t.name for t in tools],
        "model": state.model_status,
        "voice": voice_status(),
    }


@app.get("/api/agent/history")
async def history(request: Request, conversation: str = Query(...), groupId: int | None = Query(None)):
    _, ctx = await load_context(request, groupId)
    config = {"configurable": {"thread_id": thread_id(ctx, conversation)}}
    snap = await reading_graph().aget_state(config)
    return {
        "messages": messages_for_ui(snap.values.get("messages", [])),
        "pending": pending_confirmations(snap),
    }


@app.delete("/api/agent/history")
async def forget(request: Request, conversation: str = Query(...), groupId: int | None = Query(None)):
    _, ctx = await load_context(request, groupId)
    tid = thread_id(ctx, conversation)
    if state.locks.get(tid) and state.locks[tid].locked():
        raise HTTPException(409, "The assistant is still answering in this conversation")
    await state.checkpointer.adelete_thread(tid)
    return {"ok": True}


class Resume(BaseModel):
    id: str = Field(min_length=1, max_length=200)
    approved: bool


class ChatRequest(BaseModel):
    groupId: int | None = None  # None: every group (site admins)
    conversation: str
    message: str | None = None
    resume: Resume | None = None


@app.post("/api/agent/chat")
async def chat(request: Request, body: ChatRequest):
    if (body.message is None) == (body.resume is None):
        raise HTTPException(400, "Send either a message or a resume")
    if body.message is not None:
        body.message = body.message.strip()
        if not body.message:
            raise HTTPException(400, "Empty message")
        if len(body.message) > settings.max_message_chars:
            raise HTTPException(400, f"Message longer than {settings.max_message_chars} characters")
    if not os.getenv("OPENAI_API_KEY"):
        raise HTTPException(503, "OPENAI_API_KEY is not set: put it in silo_Agent/.env and restart the agent")

    api, ctx = await load_context(request, body.groupId)
    tid = thread_id(ctx, body.conversation)
    lock = state.locks.setdefault(tid, asyncio.Lock())
    if lock.locked():
        raise HTTPException(409, "The assistant is still answering in this conversation")
    await lock.acquire()
    try:
        tools = build_tools(api, ctx)
        graph = build_graph(ctx, tools, state.checkpointer)
        config = {"configurable": {"thread_id": tid}, "recursion_limit": settings.max_steps}
        snap = await graph.aget_state(config)
        pending = pending_confirmations(snap)
        if body.resume is not None:
            if not any(p["id"] == body.resume.id for p in pending):
                raise HTTPException(409, "Nothing to confirm (already answered?)")
            graph_input: Any = Command(resume={body.resume.id: {"approved": body.resume.approved}})
        else:
            if pending:
                raise HTTPException(409, "Approve or reject the pending action first")
            graph_input = {"messages": [HumanMessage(body.message)]}
    except BaseException:
        lock.release()
        raise

    queue: asyncio.Queue[tuple[str, Any] | None] = asyncio.Queue()
    # The run continues if the browser goes away (an approved action finishes, and its
    # result is in the history), so it runs in its own task and the response reads a queue.
    task = asyncio.create_task(run_graph(graph, graph_input, config, queue, lock))
    state.tasks.add(task)
    task.add_done_callback(state.tasks.discard)
    return StreamingResponse(
        sse(queue),
        media_type="text/event-stream",
        headers={"Cache-Control": "no-cache", "X-Accel-Buffering": "no"},
    )


# --- voice ---------------------------------------------------------------------


async def require_user(request: Request) -> dict[str, Any]:
    """Voice costs OpenAI usage: only logged-in Silo users may use it."""
    if not settings.voice_enabled:
        raise HTTPException(404, "Voice is turned off (AGENT_VOICE=false)")
    if not os.getenv("OPENAI_API_KEY"):
        raise HTTPException(503, "OPENAI_API_KEY is not set: put it in silo_Agent/.env and restart the agent")
    token = request.cookies.get(AUTH_COOKIE)
    if not token:
        raise HTTPException(401, "Not logged in")
    try:
        return await SiloClient(settings.silo_api_url, token, state.http).get("/api/auth/me")
    except SiloApiError as e:
        if e.status in (401, 403):
            raise HTTPException(e.status, e.title) from e
        raise HTTPException(502, f"Silo API: {e}") from e


@app.post("/api/agent/voice/transcribe")
async def transcribe(request: Request):
    """The body is the recording itself (Content-Type: audio/webm, audio/ogg, audio/mp4...)."""
    await require_user(request)
    content_type = request.headers.get("content-type", "")
    if voice.audio_extension(content_type) is None:
        raise HTTPException(415, f"Unsupported audio type '{content_type}'")
    declared = request.headers.get("content-length")
    if declared and declared.isdigit() and int(declared) > settings.max_audio_bytes:
        raise HTTPException(413, "The recording is too long")
    audio = bytearray()
    async for chunk in request.stream():
        audio += chunk
        if len(audio) > settings.max_audio_bytes:
            raise HTTPException(413, "The recording is too long")
    if len(audio) < 100:
        raise HTTPException(400, "The recording is empty")
    try:
        result = await voice.transcribe(bytes(audio), content_type)
    except voice.VoiceError as e:
        raise HTTPException(e.status, e.message) from e
    if len(result["text"]) > settings.max_message_chars:
        result["text"] = result["text"][: settings.max_message_chars]
    return result


class SpeakRequest(BaseModel):
    text: str = Field(min_length=1, max_length=20000)


@app.post("/api/agent/voice/speak")
async def speak(request: Request, body: SpeakRequest):
    await require_user(request)
    text = voice.speakable(body.text, settings.max_speech_chars)
    if not text:
        raise HTTPException(400, "Nothing to read aloud")
    stream = voice.speak(text)
    # The first chunk is awaited here, so a refused key or model is a proper HTTP error
    # instead of a stream that just stops.
    try:
        first = await anext(stream)
    except StopAsyncIteration:
        raise HTTPException(502, "OpenAI returned no audio") from None
    except voice.VoiceError as e:
        raise HTTPException(e.status, e.message) from e

    async def rest() -> AsyncIterator[bytes]:
        yield first
        try:
            async for chunk in stream:
                yield chunk
        except voice.VoiceError as e:
            log.warning("speech stopped: %s", e.message)

    return StreamingResponse(
        rest(),
        media_type="application/octet-stream",
        headers={
            "Cache-Control": "no-cache",
            "X-Accel-Buffering": "no",
            "X-Audio-Format": f"pcm_s16le;rate={voice.SAMPLE_RATE};channels=1",
        },
    )


async def sse(queue: asyncio.Queue) -> AsyncIterator[str]:
    while True:
        item = await queue.get()
        if item is None:
            return
        event, data = item
        yield f"event: {event}\ndata: {json.dumps(data, default=str)}\n\n"


def describe_error(e: BaseException) -> str:
    from openai import AuthenticationError, NotFoundError, OpenAIError, PermissionDeniedError, RateLimitError

    if isinstance(e, NotFoundError):
        return f"The model '{settings.openai_model}' isn't available to this OpenAI key ({e.message}). Set OPENAI_MODEL in silo_Agent/.env."
    if isinstance(e, AuthenticationError):
        return "OpenAI refused the API key (check OPENAI_API_KEY in silo_Agent/.env)."
    if isinstance(e, PermissionDeniedError):
        return f"OpenAI refused this request: {e.message}"
    if isinstance(e, RateLimitError):
        return f"OpenAI rate limit or quota: {e.message}"
    if isinstance(e, OpenAIError):
        return f"OpenAI error: {getattr(e, 'message', None) or e}"
    from langgraph.errors import GraphRecursionError

    if isinstance(e, GraphRecursionError):
        return f"Stopped after {settings.max_steps} steps without finishing. Try a smaller request."
    return f"{type(e).__name__}: {e}"


async def run_graph(graph, graph_input: Any, config: dict, queue: asyncio.Queue, lock: asyncio.Lock) -> None:
    """Runs the graph and turns what happens into events:
    token {text}, tool_call {id, name, args}, tool_result {id, name, result, status},
    confirm {id, action, summary, details}, error {message}, done {}."""
    emit = lambda event, data: queue.put_nowait((event, data))  # noqa: E731
    try:
        async for mode, chunk in graph.astream(graph_input, config, stream_mode=["messages", "updates"]):
            if mode == "messages":
                msg, meta = chunk
                # Chunks when the model streams; the whole message otherwise (LangGraph sends each once).
                if meta.get("langgraph_node") == "agent" and isinstance(msg, AIMessage):
                    text = text_of(msg.content)
                    if text:
                        emit("token", {"text": text})
            elif mode == "updates":
                for node, update in chunk.items():
                    if node == "__interrupt__":
                        for i in update:
                            value = i.value if isinstance(i.value, dict) else {"summary": str(i.value)}
                            emit("confirm", {"id": i.id, **value})
                    elif node == "agent" and update:
                        for m in update.get("messages", []):
                            for tc in getattr(m, "tool_calls", []) or []:
                                emit("tool_call", {"id": tc["id"], "name": tc["name"], "args": tc["args"]})
                    elif node == "tools" and update:
                        for m in update.get("messages", []):
                            if isinstance(m, ToolMessage):
                                emit("tool_result", {
                                    "id": m.tool_call_id,
                                    "name": m.name,
                                    "result": clip(text_of(m.content)),
                                    "status": "error" if m.status == "error" else "done",
                                })
        emit("done", {})
    except asyncio.CancelledError:
        emit("error", {"message": "The agent was stopped."})
        raise
    except Exception as e:  # noqa: BLE001 - every failure goes to the user
        from openai import OpenAIError

        if isinstance(e, OpenAIError):
            log.warning("run failed: %s", describe_error(e))
        else:
            log.exception("run failed")
        emit("error", {"message": describe_error(e)})
    finally:
        lock.release()
        queue.put_nowait(None)


def main() -> None:
    import uvicorn

    uvicorn.run(
        "silo_agent.app:app",
        host=os.getenv("AGENT_HOST", "127.0.0.1"),
        port=int(os.getenv("AGENT_PORT", "5015")),
        log_level="info",
    )


if __name__ == "__main__":
    main()
