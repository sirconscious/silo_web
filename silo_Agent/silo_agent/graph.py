"""The LangGraph agent: a model node and a tool node in a loop (ReAct).

    START -> agent --(tool calls?)--> tools -> agent ... -> END

The graph is compiled per request with that request's tools (see tools.py)
and a shared checkpointer, so the conversation is kept per thread
(user + group + conversation) while credentials never enter the state.
"""

from __future__ import annotations

from datetime import datetime, timezone
from typing import Any

from langchain_core.messages import AIMessage, AnyMessage, SystemMessage, ToolMessage
from langchain_core.tools import BaseTool
from langchain_openai import ChatOpenAI
from langgraph.checkpoint.base import BaseCheckpointSaver
from langgraph.graph import END, START, MessagesState, StateGraph
from langgraph.prebuilt import ToolNode

from .config import settings
from .tools import RECOVERABLE, GroupContext


def make_model() -> ChatOpenAI:
    # The Responses API: gpt-5.6 models refuse function tools with reasoning on /v1/chat/completions.
    kwargs: dict[str, Any] = {
        "model": settings.openai_model,
        "streaming": True,
        "max_retries": 2,
        "use_responses_api": settings.use_responses_api,
    }
    if settings.reasoning_effort:
        kwargs["reasoning_effort"] = settings.reasoning_effort
    return ChatOpenAI(**kwargs)


def system_prompt(ctx: GroupContext, tool_names: list[str]) -> str:
    g, u = ctx.group, ctx.user
    read_only = "operate" not in ctx.permissions
    admin = (
        " They are a SITE ADMINISTRATOR: they may do everything in every group, and use the admin_* tools."
        if ctx.is_admin
        else ""
    )
    if g:
        scope = (
            f'the containers of ONE group, "{g.get("name")}" (id {g.get("id")}, status {g.get("status")}).\n'
            f'Their role in it is "{g.get("myRole") or "admin"}"; permissions: {", ".join(sorted(ctx.permissions))}.{admin}\n'
            f"Quotas of the group: at most {g.get('maxContainers')} containers; per container at most memory "
            f"{g.get('maxMemory')}, CPU {g.get('maxCpuPercent')}%, {g.get('maxPids')} processes."
        )
        only = "Act only on this group; you cannot reach other groups' containers."
    else:
        scope = (
            f'the containers of EVERY group (the "All groups" view).{admin}\n'
            "Container results carry their group's name. To create a container, say which group."
        )
        only = "Member and group-settings tools need one group: tell the user to pick it in the sidebar."
    supervisor = (
        "\n- This user is read-only here (supervisor): you can look and explain, not change containers."
        if read_only
        else ""
    )
    return f"""You are the Silo assistant. Silo is a small container engine: Alpine Linux containers with
memory, CPU and process limits, grouped in groups (tenants). You help {u.get('name')} manage {scope}
Now (UTC): {datetime.now(timezone.utc).strftime('%Y-%m-%d %H:%M')}.

How to work:
- You have exactly the user's own access: you act with their login, the Silo API checks every call,
  and your tools are the ones their role allows. Never suggest a way around a refusal.
- Use the tools for every fact about containers, usage, logs, packages, groups and members. Never
  invent ids, values or results. {only}
- If a tool returns an error (refused, over quota, wrong state, not found), explain it plainly and
  suggest what to do.
- Refer to containers by hostname, with the id when it helps. If a request could match several
  containers, groups or people, ask which one instead of guessing.
- Destructive or sensitive actions (stop, delete, lowering limits, removing packages, member and
  account changes, group status and quotas) ask the user for confirmation through the UI when you
  call the tool. Don't ask "are you sure?" in text first: call the tool, and the user gets
  Approve / Reject buttons. If they reject, don't retry.
- For several actions (e.g. "stop all containers"), call the tools one by one.
- Only claim something was done when a tool result says so.
- You can't run commands inside containers, or change the user's own password or two-factor
  login: point to the Shell button and the Account page in the web UI.{supervisor}
- Be brief. Use Markdown: short lists or small tables. Answer in the user's language.
Your tools: {', '.join(tool_names)}."""


def repair_history(messages: list[AnyMessage]) -> list[AnyMessage]:
    """Adds a 'cancelled' result to tool calls that never got one (a run cut short), since the
    model API refuses a tool call without its result."""
    answered = {m.tool_call_id for m in messages if isinstance(m, ToolMessage)}
    out = list(messages)
    fixed: list[AnyMessage] = []
    i = 0
    while i < len(out):
        m = out[i]
        fixed.append(m)
        if isinstance(m, AIMessage) and m.tool_calls:
            j = i + 1
            while j < len(out) and isinstance(out[j], ToolMessage):
                fixed.append(out[j])
                j += 1
            for tc in m.tool_calls:
                if tc["id"] not in answered:
                    fixed.append(ToolMessage(content="Cancelled: this call never ran.", tool_call_id=tc["id"], name=tc["name"]))
            i = j
            continue
        i += 1
    return fixed


def build_graph(ctx: GroupContext, tools: list[BaseTool], checkpointer: BaseCheckpointSaver):
    # One tool call at a time: each confirmation is its own pause, in order.
    model = make_model().bind_tools(tools, parallel_tool_calls=False)
    prompt = system_prompt(ctx, [t.name for t in tools])

    async def agent(state: MessagesState) -> dict[str, Any]:
        history = repair_history(state["messages"])
        reply = await model.ainvoke([SystemMessage(prompt), *history])
        return {"messages": [reply]}

    def route(state: MessagesState) -> str:
        last = state["messages"][-1]
        return "tools" if isinstance(last, AIMessage) and last.tool_calls else END

    builder = StateGraph(MessagesState)
    builder.add_node("agent", agent)
    builder.add_node("tools", ToolNode(tools, handle_tool_errors=RECOVERABLE))
    builder.add_edge(START, "agent")
    builder.add_conditional_edges("agent", route, ["tools", END])
    builder.add_edge("tools", "agent")
    return builder.compile(checkpointer=checkpointer)
