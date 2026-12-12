"""The agent's tools: thin wrappers around Silo.Api, scoped to one group.

`build_tools` makes a fresh set for every request, closed over that request's
API client (the user's cookie) and group. Nothing secret ends up in the graph
state or the checkpointer, and a tool can only reach the current group.

Which tools exist depends on the user's permissions in the group (the same
ones the API enforces): supervisors get read-only tools, owners and co-owners
get the container tools, owners also get the member tools. The API checks
every call again, so a tool can never do more than the user could in the UI.

Destructive or outward-facing actions call `confirm()`, a LangGraph
interrupt: the run pauses, the UI shows Approve / Reject, and the tool only
continues on Approve. Everything a tool does before `confirm()` must be a
read, because the tool runs again from the start when the run resumes.
"""

from __future__ import annotations

import functools
import json
import re
from dataclasses import dataclass
from typing import Any
from urllib.parse import quote, urlencode

from langchain_core.tools import BaseTool, tool
from langgraph.types import interrupt

from .silo_client import SiloApiError, SiloClient


@dataclass
class GroupContext:
    user: dict[str, Any]
    #: The current group; None = every group (site admins only, "All groups" in the UI).
    group: dict[str, Any] | None
    permissions: set[str]
    public_api_url: str

    @property
    def group_id(self) -> int | None:
        return int(self.group["id"]) if self.group else None

    @property
    def is_admin(self) -> bool:
        return self.user.get("role") == "admin"

    @property
    def scope_name(self) -> str:
        return self.group["name"] if self.group else "all groups"


class ToolError(Exception):
    """A problem the model should read and recover from (bad name, ambiguous match...)."""


# Errors that become a tool message for the model instead of failing the run.
RECOVERABLE = (SiloApiError, ToolError)


def confirm(action: str, summary: str, details: dict[str, Any] | None = None) -> bool:
    """Pauses the run until the user approves or rejects in the UI."""
    answer = interrupt({"type": "confirm", "action": action, "summary": summary, "details": details or {}})
    return isinstance(answer, dict) and answer.get("approved") is True


def rejected(summary: str) -> str:
    return f"The user rejected this action, nothing was done: {summary}. Don't retry it unless they ask again."


# --- helpers -----------------------------------------------------------------

_UNITS = {"": 1, "K": 1024, "M": 1024**2, "G": 1024**3, "T": 1024**4}


def memory_bytes(value: str | None) -> float | None:
    """'100M' -> bytes; 'max' -> infinity; None/unknown -> None."""
    if value is None:
        return None
    v = value.strip().upper()
    if v == "MAX":
        return float("inf")
    m = re.fullmatch(r"(\d+(?:\.\d+)?)\s*([KMGT]?)I?B?", v)
    return float(m.group(1)) * _UNITS[m.group(2)] if m else None


def human_bytes(n: float | None) -> str | None:
    if n is None:
        return None
    for unit in ["B", "KiB", "MiB", "GiB", "TiB"]:
        if abs(n) < 1024 or unit == "TiB":
            return f"{n:.0f} {unit}" if unit == "B" else f"{n:.1f} {unit}"
        n /= 1024
    return None


def container_brief(c: dict[str, Any]) -> dict[str, Any]:
    return {
        "id": c["id"],
        "hostname": c["hostname"],
        "status": c["status"],
        "ip": c.get("ip"),
        "memory": c.get("memory"),
        "cpuPercent": c.get("cpuPercent"),
        "maxPids": c.get("maxPids"),
        "createdAt": c.get("createdAt"),
        "startedAt": c.get("startedAt"),
        "stoppedAt": c.get("stoppedAt"),
        **({"group": c["groupName"]} if "groupName" in c else {}),
    }


def build_tools(api: SiloClient, ctx: GroupContext) -> list[BaseTool]:
    gid = ctx.group_id  # None: every group (admin)
    perms = ctx.permissions

    async def group_containers() -> list[dict[str, Any]]:
        return await api.get("/api/containers", groupId=gid)

    async def resolve_group(group: str | int) -> dict[str, Any]:
        """A group the user can see, by id or name (site admins: every group)."""
        key = str(group).strip().lower()
        groups = await api.get("/api/groups", all="true" if ctx.is_admin else None)
        hits = [g for g in groups if str(g["id"]) == key or g["name"].lower() == key]
        if len(hits) == 1:
            return hits[0]
        names = ", ".join(f"{g['name']} (id {g['id']}, {g['status']})" for g in groups) or "none"
        raise ToolError(f"No single group '{group}'. Groups: {names}.")

    async def resolve(container: str) -> dict[str, Any]:
        """A container of this group by id, id prefix or hostname."""
        key = (container or "").strip()
        if not key:
            raise ToolError("No container given.")
        items = await group_containers()
        exact = [c for c in items if c["id"] == key.lower()]
        if exact:
            return exact[0]
        by_name = [c for c in items if c["hostname"].lower() == key.lower()]
        if len(by_name) == 1:
            return by_name[0]
        if len(by_name) > 1:
            ids = ", ".join(c["id"] for c in by_name)
            raise ToolError(f"Several containers are named '{key}' ({ids}). Ask the user which one, by id.")
        if len(key) >= 4:
            by_prefix = [c for c in items if c["id"].startswith(key.lower())]
            if len(by_prefix) == 1:
                return by_prefix[0]
        names = ", ".join(f"{c['hostname']} ({c['id']})" for c in items) or "none"
        raise ToolError(f"No container '{key}' in {ctx.scope_name}. Containers: {names}.")

    def cpath(c: dict[str, Any], suffix: str = "") -> str:
        return f"/api/containers/{quote(c['id'])}{suffix}"

    def label(c: dict[str, Any]) -> str:
        where = f", group {c['groupName']}" if gid is None and c.get("groupName") else ""
        return f"{c['hostname']} ({c['id']}{where})"

    tools: list[BaseTool] = []

    # --- read-only (every role) ---------------------------------------------

    group_keys = (
        "id", "name", "description", "status", "statusReason", "myRole", "permissions",
        "maxContainers", "maxMemory", "maxCpuPercent", "maxPids", "containerCount", "memberCount", "ownerName",
    )

    @tool
    async def group_info() -> Any:
        """The current group: name, status, the user's role and permissions, quotas, container and member counts.
        In the "all groups" view: every group."""
        if gid is None:
            return [{k: g.get(k) for k in group_keys} for g in await api.get("/api/groups", all="true")]
        g = await api.get(f"/api/groups/{gid}")
        return {k: g.get(k) for k in group_keys}

    @tool
    async def list_containers() -> list[dict[str, Any]]:
        """Every container of the current group with its status, IP and limits."""
        return [container_brief(c) for c in await group_containers()]

    @tool
    async def get_container(container: str) -> dict[str, Any]:
        """One container's details. `container` is its hostname or id."""
        return await api.get(cpath(await resolve(container)))

    @tool
    async def container_stats(container: str) -> dict[str, Any]:
        """Live usage of one container: CPU, memory, processes, network, OOM kills, and its top processes.
        CPU is percent of one core and is a rate, so the very first sample can read 0."""
        c = await resolve(container)
        s = await api.get(cpath(c, "/stats"))
        st = s["container"]
        procs = sorted(s.get("processes", []), key=lambda p: (p.get("cpuPercent", 0), p.get("memoryBytes", 0)), reverse=True)
        return {
            "container": label(c),
            "status": st.get("status"),
            "cpuPercent": round(st.get("cpuPercent", 0), 1),
            "cpuLimitPercent": st.get("cpuLimitPercent"),
            "cpuThrottledCount": st.get("cpuThrottledCount"),
            "memory": human_bytes(st.get("memoryBytes")),
            "memoryLimit": human_bytes(st.get("memoryLimitBytes")),
            "memoryPeak": human_bytes(st.get("memoryPeakBytes")),
            "oomKills": st.get("oomKills"),
            "pids": st.get("pids"),
            "pidsLimit": st.get("pidsLimit"),
            "netReceived": human_bytes(st.get("netRxBytes")),
            "netSent": human_bytes(st.get("netTxBytes")),
            "topProcesses": [
                {
                    "pid": p.get("containerPid") or p.get("pid"),
                    "name": p.get("name"),
                    "command": (p.get("command") or "")[:120],
                    "cpuPercent": round(p.get("cpuPercent", 0), 1),
                    "memory": human_bytes(p.get("memoryBytes")),
                }
                for p in procs[:8]
            ],
        }

    @tool
    async def group_stats() -> dict[str, Any]:
        """Live usage of the host and of every container in the group (CPU, memory, processes, network speed)."""
        s = await api.get("/api/stats", groupId=gid)
        h = s["host"]
        return {
            "host": {
                "cpuCount": h.get("cpuCount"),
                "cpuPercent": round(h.get("cpuPercent", 0), 1),
                "memoryUsed": human_bytes(h.get("memoryUsedBytes")),
                "memoryTotal": human_bytes(h.get("memoryTotalBytes")),
                "loadAverage": h.get("loadAverage"),
            },
            "containers": [
                {
                    "container": f"{c['hostname']} ({c['id']})",
                    "status": c.get("status"),
                    "cpuPercent": round(c.get("cpuPercent", 0), 1),
                    "cpuLimitPercent": c.get("cpuLimitPercent"),
                    "memory": human_bytes(c.get("memoryBytes")),
                    "memoryLimit": human_bytes(c.get("memoryLimitBytes")),
                    "pids": c.get("pids"),
                    "pidsLimit": c.get("pidsLimit"),
                    "oomKills": c.get("oomKills"),
                    "netRxPerSec": human_bytes(c.get("netRxBytesPerSec")),
                    "netTxPerSec": human_bytes(c.get("netTxBytesPerSec")),
                }
                for c in s.get("containers", [])
            ],
        }

    @tool
    async def container_events(container: str, limit: int = 20) -> list[dict[str, Any]]:
        """The latest events (created, started, stopped, limits changed, packages, shell...) of one container, newest first."""
        c = await resolve(container)
        events = await api.get(cpath(c, "/events"), limit=max(1, min(limit, 100)))
        return [{"time": e["createdAt"], "type": e["type"], "message": e["message"]} for e in events]

    @tool
    async def search_logs(
        text: str | None = None,
        event_type: str | None = None,
        container: str | None = None,
        since: str | None = None,
        until: str | None = None,
        limit: int = 25,
    ) -> dict[str, Any]:
        """Search the events of every container in the group, newest first.
        Optional filters: `text` (in the message or hostname), `event_type` (see list_event_types),
        `container` (hostname or id), `since` / `until` (ISO 8601 UTC timestamps, `until` exclusive)."""
        params: dict[str, Any] = {"limit": max(1, min(limit, 100))}
        if gid is not None:
            params["groupId"] = gid
        if text:
            params["q"] = text
        if event_type:
            params["type"] = event_type
        if container:
            params["containerId"] = (await resolve(container))["id"]
        if since:
            params["from"] = since
        if until:
            params["to"] = until
        page = await api.get("/api/events", **params)
        return {
            "total": page.get("total"),
            "events": [
                {"time": e["createdAt"], "container": e.get("hostname"), "type": e["type"], "message": e["message"]}
                for e in page.get("items", [])
            ],
        }

    @tool
    async def list_event_types() -> list[str]:
        """The event types that exist (for search_logs)."""
        return await api.get("/api/events/types")

    @tool
    async def list_packages(container: str) -> dict[str, Any]:
        """Alpine packages installed in a running container: the ones added on purpose, and how many come with the base system."""
        c = await resolve(container)
        pkgs = await api.get(cpath(c, "/packages"))
        explicit = [f"{p['name']} {p['version']}" for p in pkgs if p.get("explicit")]
        return {"container": label(c), "explicit": explicit, "total": len(pkgs)}

    @tool
    async def search_packages(container: str, query: str) -> list[dict[str, Any]]:
        """Search the Alpine package repositories from a running container (apk search)."""
        c = await resolve(container)
        found = await api.get(cpath(c, "/packages/search"), q=query)
        return [
            {"name": p["name"], "version": p["version"], "description": p.get("description", ""), "installed": p.get("installed")}
            for p in found[:25]
        ]

    @tool
    async def report_link(container: str | None = None) -> dict[str, str]:
        """A download link to the PDF report of one container, or of the whole group when `container` is empty.
        Give the link to the user as a markdown link; the browser downloads it with their login."""
        if container:
            c = await resolve(container)
            return {"url": f"{ctx.public_api_url}{cpath(c, '/report.pdf')}", "title": f"Report of {c['hostname']}"}
        if gid is None:
            return {"url": f"{ctx.public_api_url}/api/report.pdf", "title": "Report of every container"}
        return {
            "url": f"{ctx.public_api_url}/api/report.pdf?{urlencode({'groupId': gid})}",
            "title": f"Report of the group {ctx.scope_name}",
        }

    tools += [
        group_info, list_containers, get_container, container_stats, group_stats,
        container_events, search_logs, list_event_types, list_packages, search_packages, report_link,
    ]

    # --- containers (owner, co-owner) ---------------------------------------

    if "operate" in perms:

        @tool
        async def create_container(
            hostname: str | None = None,
            memory: str | None = None,
            cpu_percent: int | None = None,
            max_pids: int | None = None,
            group: str | None = None,
        ) -> dict[str, Any]:
            """Creates a container in the group (status `created`; it doesn't run until started).
            Defaults: hostname 'silo', memory '100M', cpu_percent 50, max_pids 20. Memory like '64M', '1G'.
            The group's quotas apply. `group` (name or id) is only needed in the "all groups" view."""
            target = gid
            if target is None:
                if not group:
                    raise ToolError("In the all-groups view, say which group (name or id) to create it in.")
                target = (await resolve_group(group))["id"]
            body: dict[str, Any] = {"groupId": target}
            if hostname:
                body["hostname"] = hostname
            if memory:
                body["memory"] = memory
            if cpu_percent is not None:
                body["cpuPercent"] = cpu_percent
            if max_pids is not None:
                body["maxPids"] = max_pids
            return container_brief(await api.post("/api/containers", body))

        @tool
        async def start_container(container: str) -> dict[str, Any]:
            """Starts a container (a stopped one resumes with its files and IP)."""
            c = await resolve(container)
            return container_brief(await api.post(cpath(c, "/start")))

        @tool
        async def stop_container(container: str) -> Any:
            """Stops a running container: kills its processes (SIGKILL), keeps its files and IP. Asks the user first."""
            c = await resolve(container)
            summary = f"Stop {label(c)}: its processes are killed (files and IP are kept)"
            if not confirm("stop_container", summary, {"container": label(c), "status": c["status"]}):
                return rejected(summary)
            return container_brief(await api.post(cpath(c, "/stop")))

        @tool
        async def delete_container(container: str) -> str:
            """Deletes a container for good: stops it and removes its files. Asks the user first."""
            c = await resolve(container)
            summary = f"Delete {label(c)} for good: its files are removed, this can't be undone"
            if not confirm("delete_container", summary, {"container": label(c), "status": c["status"], "ip": c.get("ip")}):
                return rejected(summary)
            await api.delete(cpath(c))
            return f"Deleted {label(c)}."

        @tool
        async def update_limits(
            container: str,
            memory: str | None = None,
            cpu_percent: int | None = None,
            max_pids: int | None = None,
        ) -> Any:
            """Changes a container's limits (applied live if it runs). Memory like '64M', '1G' or 'max';
            cpu_percent is percent of one core; max_pids the process limit. Lowering a limit asks the user first."""
            c = await resolve(container)
            body: dict[str, Any] = {}
            changes, decreases = [], []
            if memory is not None and memory != c["memory"]:
                body["memory"] = memory
                changes.append(f"memory {c['memory']} → {memory}")
                old, new = memory_bytes(c["memory"]), memory_bytes(memory)
                if old is None or new is None or new < old:
                    decreases.append("memory")
            if cpu_percent is not None and cpu_percent != c["cpuPercent"]:
                body["cpuPercent"] = cpu_percent
                changes.append(f"CPU {c['cpuPercent']}% → {cpu_percent}%")
                if cpu_percent < c["cpuPercent"]:
                    decreases.append("cpu")
            if max_pids is not None and max_pids != c["maxPids"]:
                body["maxPids"] = max_pids
                changes.append(f"processes {c['maxPids']} → {max_pids}")
                if max_pids < c["maxPids"]:
                    decreases.append("pids")
            if not body:
                return f"Nothing to change: {label(c)} already has memory {c['memory']}, CPU {c['cpuPercent']}%, {c['maxPids']} processes."
            summary = f"Change the limits of {label(c)}: " + ", ".join(changes)
            if decreases:
                note = " (lowering a limit on a running container can kill its processes)" if c["status"] == "running" else ""
                if not confirm("update_limits", summary + note, {"container": label(c), "changes": changes}):
                    return rejected(summary)
            return container_brief(await api.patch(cpath(c, "/limits"), body))

        @tool
        async def install_packages(container: str, packages: list[str]) -> dict[str, Any]:
            """Installs Alpine packages (apk add) in a running container, e.g. ["curl", "htop"]. At most 20."""
            c = await resolve(container)
            res = await api.post(cpath(c, "/packages"), {"packages": packages})
            return {
                "container": label(c),
                "output": (res.get("output") or "")[-1500:],
                "explicitNow": [p["name"] for p in res.get("installed", []) if p.get("explicit")],
            }

        @tool
        async def remove_package(container: str, package: str) -> Any:
            """Removes an Alpine package (apk del) from a running container. Asks the user first."""
            c = await resolve(container)
            summary = f"Remove the package {package} from {label(c)}"
            if not confirm("remove_package", summary, {"container": label(c), "package": package}):
                return rejected(summary)
            res = await api.delete(cpath(c, f"/packages/{quote(package)}"))
            return {"container": label(c), "output": ((res or {}).get("output") or "")[-1500:]}

        tools += [
            create_container, start_container, stop_container, delete_container,
            update_limits, install_packages, remove_package,
        ]

    # --- members and invites (owner) ----------------------------------------

    if "manageMembers" in perms and gid is not None:
        g = f"/api/groups/{gid}"

        async def resolve_member(member: str) -> dict[str, Any]:
            key = (member or "").strip().lower()
            members = await api.get(f"{g}/members")
            hits = [
                m for m in members
                if str(m["userId"]) == key or m["email"].lower() == key or m["name"].lower() == key
            ]
            if len(hits) == 1:
                return hits[0]
            listing = ", ".join(f"{m['name']} <{m['email']}> (id {m['userId']}, {m['role']})" for m in members)
            if hits:
                raise ToolError(f"Several members match '{member}': {listing}. Ask the user which one (by email).")
            raise ToolError(f"No member '{member}'. Members: {listing}.")

        def who(m: dict[str, Any]) -> str:
            return f"{m['name']} <{m['email']}> ({m['role']})"

        @tool
        async def list_members() -> list[dict[str, Any]]:
            """The group's members with their role, and whether they are blocked."""
            members = await api.get(f"{g}/members")
            return [
                {"userId": m["userId"], "name": m["name"], "email": m["email"], "role": m["role"], "blocked": m["blocked"], "joinedAt": m["joinedAt"]}
                for m in members
            ]

        @tool
        async def list_invites() -> list[dict[str, Any]]:
            """The group's invitations (pending, accepted, declined, revoked, expired)."""
            invites = await api.get(f"{g}/invites")
            return [
                {"id": i["id"], "email": i["email"], "role": i["role"], "status": i["status"], "expiresAt": i["expiresAt"]}
                for i in invites
            ]

        @tool
        async def invite_member(email: str, role: str) -> Any:
            """Invites someone by email as 'coowner' or 'supervisor' (an email with a link is sent). Asks the user first."""
            if role not in ("coowner", "supervisor"):
                raise ToolError("role must be 'coowner' or 'supervisor'.")
            summary = f"Invite {email} to {ctx.scope_name} as {role} (an email is sent to them)"
            if not confirm("invite_member", summary, {"email": email, "role": role}):
                return rejected(summary)
            res = await api.post(f"{g}/invites", {"email": email, "role": role})
            return {
                "inviteId": res["invite"]["id"],
                "emailSent": res.get("emailSent"),
                "emailError": res.get("emailError"),
                "link": res.get("link"),
            }

        @tool
        async def revoke_invite(invite_id: int) -> str:
            """Revokes a pending invitation (its link stops working). Asks the user first."""
            invites = await api.get(f"{g}/invites")
            inv = next((i for i in invites if i["id"] == invite_id), None)
            if inv is None:
                raise ToolError(f"No invitation {invite_id} in this group.")
            summary = f"Revoke the invitation of {inv['email']} ({inv['role']})"
            if not confirm("revoke_invite", summary, {"email": inv["email"], "role": inv["role"]}):
                return rejected(summary)
            await api.delete(f"{g}/invites/{invite_id}")
            return f"Revoked the invitation of {inv['email']}."

        @tool
        async def change_member_role(member: str, role: str) -> Any:
            """Changes a member's role: 'coowner' or 'supervisor', or 'owner' to transfer the ownership
            (the user then becomes co-owner). `member` is their email, name or user id. Asks the user first."""
            if role not in ("owner", "coowner", "supervisor"):
                raise ToolError("role must be 'owner', 'coowner' or 'supervisor'.")
            m = await resolve_member(member)
            summary = f"Change the role of {who(m)} to {role}"
            if role == "owner":
                summary = f"Transfer the ownership of {ctx.scope_name} to {who(m)}: you become co-owner"
            if not confirm("change_member_role", summary, {"member": who(m), "role": role}):
                return rejected(summary)
            await api.patch(f"{g}/members/{m['userId']}", {"role": role})
            return f"{m['name']} is now {role}."

        @tool
        async def kick_member(member: str) -> str:
            """Removes a member from the group (they can be invited again). Asks the user first."""
            m = await resolve_member(member)
            summary = f"Remove {who(m)} from {ctx.scope_name}"
            if not confirm("kick_member", summary, {"member": who(m)}):
                return rejected(summary)
            await api.delete(f"{g}/members/{m['userId']}")
            return f"Removed {m['name']}."

        @tool
        async def block_member(member: str) -> str:
            """Blocks a member: removes them and refuses their future invites. Asks the user first."""
            m = await resolve_member(member)
            summary = f"Block {who(m)}: they are removed and can't be invited again until unblocked"
            if not confirm("block_member", summary, {"member": who(m)}):
                return rejected(summary)
            await api.post(f"{g}/members/{m['userId']}/block")
            return f"Blocked {m['name']}."

        @tool
        async def unblock_member(member: str) -> str:
            """Unblocks a blocked member (they can be invited again)."""
            m = await resolve_member(member)
            await api.post(f"{g}/members/{m['userId']}/unblock")
            return f"Unblocked {m['name']}."

        tools += [
            list_members, list_invites, invite_member, revoke_invite,
            change_member_role, kick_member, block_member, unblock_member,
        ]

    # --- the group's settings (owner, admin) -------------------------------

    if "manageGroup" in perms and gid is not None:

        @tool
        async def update_group(name: str | None = None, description: str | None = None) -> dict[str, Any]:
            """Renames the current group or changes its description."""
            body = {k: v for k, v in {"name": name, "description": description}.items() if v is not None}
            if not body:
                raise ToolError("Give a new name or description.")
            g = await api.patch(f"/api/groups/{gid}", body)
            return {k: g.get(k) for k in ("id", "name", "description", "status")}

        @tool
        async def delete_group() -> str:
            """Deletes the current group AND every container in it, for good. Asks the user first."""
            cs = await group_containers()
            summary = (
                f"Delete the group {ctx.scope_name} and its {len(cs)} container(s) "
                f"({', '.join(c['hostname'] for c in cs) or 'none'}) for good"
            )
            if not confirm("delete_group", summary, {"group": ctx.scope_name, "containers": len(cs)}):
                return rejected(summary)
            await api.delete(f"/api/groups/{gid}")
            return f"Deleted the group {ctx.scope_name}."

        tools += [update_group, delete_group]

    # --- the user's own account (everyone) -----------------------------------

    @tool
    async def my_groups() -> list[dict[str, Any]]:
        """The groups the user is in, with their role and each group's status."""
        return [
            {"id": g["id"], "name": g["name"], "status": g["status"], "myRole": g.get("myRole"), "containerCount": g.get("containerCount")}
            for g in await api.get("/api/groups")
        ]

    @tool
    async def my_invites() -> list[dict[str, Any]]:
        """Invitations the user received and hasn't answered."""
        return [
            {"id": i["id"], "group": i["groupName"], "role": i["role"], "invitedBy": i.get("invitedByName"), "expiresAt": i["expiresAt"]}
            for i in await api.get("/api/invites")
        ]

    @tool
    async def answer_invite(invite_id: int, accept: bool) -> Any:
        """Accepts or declines an invitation the user received. Asks the user first."""
        inv = next((i for i in await api.get("/api/invites") if i["id"] == invite_id), None)
        if inv is None:
            raise ToolError(f"No pending invitation {invite_id}.")
        summary = f"{'Accept' if accept else 'Decline'} the invitation to {inv['groupName']} as {inv['role']}"
        if not confirm("answer_invite", summary, {"group": inv["groupName"], "role": inv["role"]}):
            return rejected(summary)
        res = await api.post(f"/api/invites/{invite_id}/{'accept' if accept else 'decline'}")
        return {"group": res.get("groupName"), "status": res.get("status")}

    @tool
    async def create_group(name: str, description: str | None = None) -> dict[str, Any]:
        """Creates a new group owned by the user. It stays pending until a site admin approves it."""
        g = await api.post("/api/groups", {"name": name, "description": description or ""})
        return {k: g.get(k) for k in ("id", "name", "status")}

    tools += [my_groups, my_invites, answer_invite, create_group]

    if gid is not None and ctx.group and ctx.group.get("myRole") in ("coowner", "supervisor"):

        @tool
        async def leave_group() -> str:
            """The user leaves the current group (they lose access to it). Asks the user first."""
            summary = f"Leave the group {ctx.scope_name}: you lose access to its containers"
            if not confirm("leave_group", summary, {"group": ctx.scope_name}):
                return rejected(summary)
            await api.post(f"/api/groups/{gid}/leave")
            return f"Left {ctx.scope_name}."

        tools.append(leave_group)

    # --- site administration (site admins only) -------------------------------

    if ctx.is_admin:

        async def resolve_user(user: str) -> dict[str, Any]:
            key = str(user).strip().lower()
            users = await api.get("/api/admin/users")
            hits = [u["user"] for u in users if str(u["user"]["id"]) == key or u["user"]["email"].lower() == key or u["user"]["name"].lower() == key]
            if len(hits) == 1:
                return hits[0]
            raise ToolError(f"No single user '{user}'" + (" (several match; use the email)." if hits else "."))

        def person(u: dict[str, Any]) -> str:
            return f"{u['name']} <{u['email']}>"

        @tool
        async def admin_list_users() -> list[dict[str, Any]]:
            """Admin: every user account with site role, disabled flag, two-factor, last login and groups."""
            return [
                {
                    "id": u["user"]["id"], "name": u["user"]["name"], "email": u["user"]["email"],
                    "role": u["user"]["role"], "disabled": u["user"]["disabled"],
                    "twoFactor": u["user"].get("twoFactorEnabled"), "lastLoginAt": u["user"].get("lastLoginAt"),
                    "groups": [f"{m['groupName']} ({m['role']}{', blocked' if m.get('blocked') else ''})" for m in u.get("groups", [])],
                }
                for u in await api.get("/api/admin/users")
            ]

        @tool
        async def admin_update_user(user: str, site_role: str | None = None, disabled: bool | None = None, name: str | None = None) -> Any:
            """Admin: changes an account (by email, name or id): site_role 'user' or 'admin', disable / enable, rename.
            Asks the user first."""
            u = await resolve_user(user)
            body = {k: v for k, v in {"role": site_role, "disabled": disabled, "name": name}.items() if v is not None}
            if not body:
                raise ToolError("Nothing to change.")
            summary = f"Change the account of {person(u)}: " + ", ".join(f"{k} → {v}" for k, v in body.items())
            if not confirm("admin_update_user", summary, {"user": person(u), **body}):
                return rejected(summary)
            r = await api.patch(f"/api/admin/users/{u['id']}", body)
            return r.get("user", r)

        @tool
        async def admin_delete_user(user: str) -> str:
            """Admin: deletes an account for good (refused while they own a group). Asks the user first."""
            u = await resolve_user(user)
            summary = f"Delete the account of {person(u)} for good"
            if not confirm("admin_delete_user", summary, {"user": person(u)}):
                return rejected(summary)
            await api.delete(f"/api/admin/users/{u['id']}")
            return f"Deleted {person(u)}."

        @tool
        async def admin_reset_two_factor(user: str) -> str:
            """Admin: turns off someone's two-factor login (lost phone and recovery codes). Asks the user first."""
            u = await resolve_user(user)
            summary = f"Turn off the two-factor login of {person(u)}"
            if not confirm("admin_reset_two_factor", summary, {"user": person(u)}):
                return rejected(summary)
            await api.delete(f"/api/admin/users/{u['id']}/2fa")
            return f"Two-factor login turned off for {person(u)}."

        @tool
        async def admin_list_groups(status: str | None = None) -> list[dict[str, Any]]:
            """Admin: every group, optionally only one status (pending, active, rejected, suspended)."""
            return [
                {k: g.get(k) for k in ("id", "name", "status", "statusReason", "ownerName", "ownerEmail", "containerCount", "memberCount", "maxContainers", "maxMemory", "maxCpuPercent", "maxPids")}
                for g in await api.get("/api/admin/groups", status=status)
            ]

        @tool
        async def admin_set_group_status(group: str, status: str, reason: str | None = None) -> Any:
            """Admin: approve (status 'active'), reject, suspend or reactivate a group. Suspending or rejecting stops
            its running containers. The owner gets an email. Asks the user first."""
            if status not in ("active", "rejected", "suspended"):
                raise ToolError("status must be 'active', 'rejected' or 'suspended'.")
            g = await resolve_group(group)
            summary = f"Set the group {g['name']} to {status}" + (f" ({reason})" if reason else "")
            if status != "active":
                summary += ": its running containers are stopped"
            if not confirm("admin_set_group_status", summary, {"group": g["name"], "status": status}):
                return rejected(summary)
            r = await api.post(f"/api/admin/groups/{g['id']}/status", {"status": status, "reason": reason})
            return {k: r.get(k) for k in ("id", "name", "status", "statusReason")}

        @tool
        async def admin_set_quota(
            group: str,
            max_containers: int | None = None,
            max_memory: str | None = None,
            max_cpu_percent: int | None = None,
            max_pids: int | None = None,
        ) -> Any:
            """Admin: changes a group's quotas (existing containers keep their limits). Asks the user first."""
            g = await resolve_group(group)
            new = {
                "maxContainers": g["maxContainers"] if max_containers is None else max_containers,
                "maxMemory": g["maxMemory"] if max_memory is None else max_memory,
                "maxCpuPercent": g["maxCpuPercent"] if max_cpu_percent is None else max_cpu_percent,
                "maxPids": g["maxPids"] if max_pids is None else max_pids,
            }
            changes = [f"{k} {g[k]} → {v}" for k, v in new.items() if g[k] != v]
            if not changes:
                return "Nothing to change."
            summary = f"Change the quotas of {g['name']}: " + ", ".join(changes)
            if not confirm("admin_set_quota", summary, {"group": g["name"], "changes": changes}):
                return rejected(summary)
            r = await api.patch(f"/api/admin/groups/{g['id']}/quota", new)
            return {k: r.get(k) for k in ("name", "maxContainers", "maxMemory", "maxCpuPercent", "maxPids")}

        @tool
        async def admin_add_member(group: str, email: str, role: str) -> Any:
            """Admin: puts an existing account straight into a group (no invite) as 'owner', 'coowner' or
            'supervisor', or changes their role there. Asks the user first."""
            g = await resolve_group(group)
            summary = f"Add {email} to {g['name']} as {role} (no invitation)"
            if not confirm("admin_add_member", summary, {"group": g["name"], "email": email, "role": role}):
                return rejected(summary)
            members = await api.post(f"/api/admin/groups/{g['id']}/members", {"email": email, "role": role})
            return [{"name": m["name"], "email": m["email"], "role": m["role"]} for m in members]

        tools += [
            admin_list_users, admin_update_user, admin_delete_user, admin_reset_two_factor,
            admin_list_groups, admin_set_group_status, admin_set_quota, admin_add_member,
        ]

    for t in tools:
        as_text(t)
    return tools


def as_text(t: Any) -> None:
    """Makes a tool return JSON text: a list or dict result would otherwise be taken
    for message content blocks, which the model API refuses."""
    run = t.coroutine

    @functools.wraps(run)
    async def wrapped(*args: Any, **kwargs: Any) -> str:
        r = await run(*args, **kwargs)
        return r if isinstance(r, str) else json.dumps(r, ensure_ascii=False, default=str)

    t.coroutine = wrapped
