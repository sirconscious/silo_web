// Client for the Silo agent (../silo_Agent), the AI assistant. Like the API,
// it runs in the browser and sends the login cookie: the agent forwards it to
// the API, so it acts as the logged-in user and can't do more than they can.

import { ApiError } from "@/lib/api"

export const AGENT_URL = (process.env.NEXT_PUBLIC_SILO_AGENT_URL ?? "http://localhost:5015").replace(/\/$/, "")

export interface ModelStatus {
  model: string
  keySet: boolean
  ok: boolean
  error: string | null
}

/** Voice: speech to text and text to speech, done by the agent (the OpenAI key stays there). */
export interface VoiceStatus {
  enabled: boolean
  sttModel: string
  ttsModel: string
  voice: string
  maxAudioBytes: number
}

export interface AgentSession {
  user: { id: number; name: string }
  /** id null: every group (the "All groups" view of site admins). */
  group: { id: number | null; name: string; status: string; role: string }
  siteRole: "user" | "admin"
  permissions: string[]
  readOnly: boolean
  tools: string[]
  model: ModelStatus
  /** Missing on an agent older than the voice feature. */
  voice?: VoiceStatus
}

/** A confirmation the agent waits for (stop, delete, lower limits, member changes...). */
export interface Confirmation {
  id: string
  action: string
  summary: string
  details: Record<string, unknown>
}

export type ChatItem =
  | { role: "user"; text: string; voice?: boolean }
  | { role: "assistant"; text: string }
  | {
      role: "tool"
      id: string
      name: string
      args: Record<string, unknown>
      result: string | null
      status: "pending" | "done" | "error"
    }

export interface History {
  messages: ChatItem[]
  pending: Confirmation[]
}

/** What the agent streams while it works. */
export type AgentEvent =
  | { type: "token"; text: string }
  | { type: "tool_call"; id: string; name: string; args: Record<string, unknown> }
  | { type: "tool_result"; id: string; name: string; result: string; status: "done" | "error" }
  | ({ type: "confirm" } & Confirmation)
  | { type: "error"; message: string }
  | { type: "done" }

export async function agentFetch(path: string, init?: RequestInit): Promise<Response> {
  let res: Response
  try {
    res = await fetch(`${AGENT_URL}${path}`, {
      ...init,
      headers: init?.headers ?? (init?.body ? { "Content-Type": "application/json" } : undefined),
      cache: "no-store",
      credentials: "include",
    })
  } catch {
    throw new ApiError(0, "Can't reach the assistant", `Is silo_Agent running at ${AGENT_URL}?`)
  }
  if (!res.ok) {
    let title = res.statusText || `HTTP ${res.status}`
    let detail: string | undefined
    try {
      const body = await res.json()
      // FastAPI: { detail: "..." }; our own: { title, detail }
      if (body.title) title = body.title
      detail = typeof body.detail === "string" ? body.detail : JSON.stringify(body.detail)
    } catch {
      // not JSON
    }
    throw new ApiError(res.status, title, detail)
  }
  return res
}

/** groupId undefined: every group (site admins). */
const q = (groupId: number | undefined, conversation?: string) => {
  const p = new URLSearchParams()
  if (groupId !== undefined) p.set("groupId", String(groupId))
  if (conversation) p.set("conversation", conversation)
  const s = p.toString()
  return s ? `?${s}` : ""
}

export const agentApi = {
  session: async (groupId: number | undefined) => (await agentFetch(`/api/agent/session${q(groupId)}`)).json() as Promise<AgentSession>,
  history: async (groupId: number | undefined, conversation: string) =>
    (await agentFetch(`/api/agent/history${q(groupId, conversation)}`)).json() as Promise<History>,
  forget: async (groupId: number | undefined, conversation: string) => {
    await agentFetch(`/api/agent/history${q(groupId, conversation)}`, { method: "DELETE" })
  },
  /**
   * Sends a message (or answers a confirmation) and calls `onEvent` for each
   * streamed event until the agent is done. Resolves when the stream ends.
   */
  chat: async (
    body: { groupId: number | null; conversation: string } & (
      | { message: string }
      | { resume: { id: string; approved: boolean } }
    ),
    onEvent: (e: AgentEvent) => void,
    signal?: AbortSignal,
  ) => {
    const res = await agentFetch("/api/agent/chat", { method: "POST", body: JSON.stringify(body), signal })
    const reader = res.body!.pipeThrough(new TextDecoderStream()).getReader()
    let buffer = ""
    for (;;) {
      const { value, done } = await reader.read()
      if (done) break
      buffer += value
      let end: number
      while ((end = buffer.indexOf("\n\n")) >= 0) {
        const block = buffer.slice(0, end)
        buffer = buffer.slice(end + 2)
        let type = "message"
        let data = ""
        for (const line of block.split("\n")) {
          if (line.startsWith("event: ")) type = line.slice(7)
          else if (line.startsWith("data: ")) data += line.slice(6)
        }
        if (data) onEvent({ type, ...JSON.parse(data) } as AgentEvent)
      }
    }
  },
}

/** The conversation of this browser for a group (kept in localStorage). */
export function conversationId(groupId: number | undefined, renew = false): string {
  const key = `silo.assistant.${groupId ?? "all"}`
  let id = renew ? null : localStorage.getItem(key)
  if (!id) {
    id = crypto.randomUUID().replace(/-/g, "")
    localStorage.setItem(key, id)
  }
  return id
}

/** Tool names as the UI shows them. */
export const toolLabels: Record<string, string> = {
  group_info: "Read the group",
  list_containers: "List containers",
  get_container: "Read a container",
  container_stats: "Container usage",
  group_stats: "Group usage",
  container_events: "Container events",
  search_logs: "Search the logs",
  list_event_types: "Event types",
  list_packages: "List packages",
  search_packages: "Search packages",
  report_link: "PDF report link",
  create_container: "Create a container",
  start_container: "Start a container",
  stop_container: "Stop a container",
  delete_container: "Delete a container",
  update_limits: "Change limits",
  install_packages: "Install packages",
  remove_package: "Remove a package",
  list_members: "List members",
  list_invites: "List invitations",
  invite_member: "Invite someone",
  revoke_invite: "Revoke an invitation",
  change_member_role: "Change a role",
  kick_member: "Remove a member",
  block_member: "Block a member",
  unblock_member: "Unblock a member",
  update_group: "Edit the group",
  delete_group: "Delete the group",
  my_groups: "My groups",
  my_invites: "My invitations",
  answer_invite: "Answer an invitation",
  create_group: "Create a group",
  leave_group: "Leave the group",
  admin_list_users: "Users (admin)",
  admin_update_user: "Change an account (admin)",
  admin_delete_user: "Delete an account (admin)",
  admin_reset_two_factor: "Reset two-factor (admin)",
  admin_list_groups: "All groups (admin)",
  admin_set_group_status: "Group status (admin)",
  admin_set_quota: "Group quotas (admin)",
  admin_add_member: "Add a member (admin)",
}
