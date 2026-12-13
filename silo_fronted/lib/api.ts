// Client for the Silo API (Silo.Api). Every call runs in the browser; the API
// allows CORS from http://localhost:3000, with credentials: the login is an
// httpOnly cookie (silo_auth) that the browser sends by itself.

export const API_URL = (process.env.NEXT_PUBLIC_SILO_API_URL ?? "http://localhost:5014").replace(
  /\/$/,
  "",
)

export type ContainerStatus = "created" | "running" | "stopped"

export interface Container {
  id: string
  hostname: string
  memory: string
  cpuPercent: number
  maxPids: number
  ip: string
  status: ContainerStatus
  createdAt: string
  updatedAt: string
  startedAt: string | null
  stoppedAt: string | null
  groupId: number
  groupName: string
}

export interface ContainerEvent {
  id: number
  containerId: string
  type: string
  message: string
  createdAt: string
}

export interface Health {
  status: string
  root: boolean
}

export interface CreateContainerRequest {
  groupId: number
  hostname?: string
  memory?: string
  cpuPercent?: number
  maxPids?: number
  ip?: string
}

export interface UpdateLimitsRequest {
  memory?: string
  cpuPercent?: number
  maxPids?: number
}

/** An error the API answered with (problem details), or a network failure (status 0). */
export class ApiError extends Error {
  constructor(
    public status: number,
    public title: string,
    public detail?: string,
    /** Raw output: apk's for a package operation, the engine scripts' for a container action. */
    public output?: string,
    /** Why an engine action failed, e.g. "out_of_memory" (see Silo.Api/Services/EngineErrors.cs). */
    public code?: string,
  ) {
    super(detail ? `${title}: ${detail}` : title)
  }
}

/** Fired when the API answers 401: the session provider sends the user to the login page. */
export const UNAUTHORIZED_EVENT = "silo:unauthorized"

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let res: Response
  try {
    res = await fetch(`${API_URL}${path}`, {
      ...init,
      headers: init?.body ? { "Content-Type": "application/json" } : undefined,
      cache: "no-store",
      credentials: "include",
    })
  } catch {
    throw new ApiError(0, "Can't reach the Silo API", `Is it running at ${API_URL}?`)
  }

  if (res.status === 401 && !path.startsWith("/api/auth/login") && typeof window !== "undefined") {
    window.dispatchEvent(new Event(UNAUTHORIZED_EVENT))
  }
  if (!res.ok) throw await toApiError(res)
  if (res.status === 204) return undefined as T
  return res.json() as Promise<T>
}

/** The problem details of a failed response as an ApiError. */
async function toApiError(res: Response) {
  let title = res.statusText || `HTTP ${res.status}`
  let detail: string | undefined
  let output: string | undefined
  let code: string | undefined
  try {
    const body = await res.json()
    title = body.title ?? title
    detail = body.detail ?? undefined
    output = body.output ?? undefined
    code = body.code ?? undefined
    // ASP.NET validation problems: { errors: { field: [messages] } }
    if (!detail && body.errors) {
      detail = Object.values(body.errors as Record<string, string[]>)
        .flat()
        .join(" ")
    }
  } catch {
    // body wasn't JSON
  }
  return new ApiError(res.status, title, detail, output, code)
}

const json = (body: unknown) => JSON.stringify(body)

/** `?groupId=` for a group, nothing for every group (site admins). */
const scope = (groupId?: number, first = true) =>
  groupId === undefined ? "" : `${first ? "?" : "&"}groupId=${groupId}`

export const api = {
  health: () => request<Health>("/api/health"),
  list: (groupId?: number) => request<Container[]>(`/api/containers${scope(groupId)}`),
  get: (id: string) => request<Container>(`/api/containers/${encodeURIComponent(id)}`),
  create: (body: CreateContainerRequest) =>
    request<Container>("/api/containers", { method: "POST", body: json(body) }),
  start: (id: string) =>
    request<Container>(`/api/containers/${encodeURIComponent(id)}/start`, { method: "POST" }),
  stop: (id: string) =>
    request<Container>(`/api/containers/${encodeURIComponent(id)}/stop`, { method: "POST" }),
  updateLimits: (id: string, body: UpdateLimitsRequest) =>
    request<Container>(`/api/containers/${encodeURIComponent(id)}/limits`, {
      method: "PATCH",
      body: json(body),
    }),
  remove: (id: string) =>
    request<void>(`/api/containers/${encodeURIComponent(id)}`, { method: "DELETE" }),
  events: (id: string, limit = 100) =>
    request<ContainerEvent[]>(`/api/containers/${encodeURIComponent(id)}/events?limit=${limit}`),
}

/** WebSocket URL of a container's web shell (see ShellRelay in Silo.Api). */
export function shellUrl(id: string, cols: number, rows: number) {
  const base = API_URL.replace(/^http/, "ws")
  return `${base}/api/containers/${encodeURIComponent(id)}/shell?cols=${cols}&rows=${rows}`
}

// Live usage (GET /api/stats and /api/containers/{id}/stats).

export interface HostStats {
  cpuCount: number
  cpuPercent: number
  memoryTotalBytes: number
  memoryUsedBytes: number
  loadAverage: number[]
}

export interface ContainerStats {
  id: string
  hostname: string
  status: ContainerStatus
  /** Percent of one CPU core, like top (200 = two cores). */
  cpuPercent: number
  cpuLimitPercent: number
  cpuThrottledCount: number
  memoryBytes: number
  memoryLimitBytes: number | null
  memoryPeakBytes: number
  memoryAnonBytes: number
  memoryFileBytes: number
  memoryKernelBytes: number
  oomKills: number
  pids: number
  pidsLimit: number | null
  netRxBytes: number
  netTxBytes: number
  netRxBytesPerSec: number
  netTxBytesPerSec: number
}

export interface ProcessStats {
  pid: number
  containerPid: number | null
  name: string
  command: string
  state: string
  cpuPercent: number
  memoryBytes: number
  threads: number
}

export interface StatsSnapshot {
  time: string
  host: HostStats
  containers: ContainerStats[]
}

export interface ContainerStatsDetail {
  time: string
  container: ContainerStats
  processes: ProcessStats[]
}

export const statsApi = {
  all: (groupId?: number) => request<StatsSnapshot>(`/api/stats${scope(groupId)}`),
  one: (id: string) =>
    request<ContainerStatsDetail>(`/api/containers/${encodeURIComponent(id)}/stats`),
}

// Alpine packages (apk) inside a running container.

export interface PackageInfo {
  name: string
  version: string
  description: string
  installed: boolean
  /** Installed on purpose, not only as a dependency. */
  explicit: boolean
}

export interface PackageChangeResult {
  output: string
  installed: PackageInfo[]
}

const pkgPath = (id: string) => `/api/containers/${encodeURIComponent(id)}/packages`

export const packagesApi = {
  list: (id: string) => request<PackageInfo[]>(pkgPath(id)),
  search: (id: string, q: string) =>
    request<PackageInfo[]>(`${pkgPath(id)}/search?q=${encodeURIComponent(q)}`),
  install: (id: string, packages: string[]) =>
    request<PackageChangeResult>(pkgPath(id), { method: "POST", body: json({ packages }) }),
  remove: (id: string, name: string) =>
    request<PackageChangeResult>(`${pkgPath(id)}/${encodeURIComponent(name)}`, {
      method: "DELETE",
    }),
}

// Events of every container (the Logs page): GET /api/events, server-side pages.

export interface EventRow extends ContainerEvent {
  hostname: string
}

export interface EventPage {
  /** Newest first. */
  items: EventRow[]
  /** Events matching the filters, all pages together. */
  total: number
  /** How many matching events are newer than this page. */
  offset: number
  hasNewer: boolean
  hasOlder: boolean
}

export interface EventFilters {
  /** The group (required unless site admin). */
  groupId?: number
  containerId?: string
  type?: string
  /** ISO timestamps; `to` is exclusive. */
  from?: string
  to?: string
  q?: string
}

/** Which page: the newest (nothing), older than an id, newer than an id, or the oldest. */
export type EventCursor = { before?: number; after?: number; last?: boolean }

function eventQuery(filters: EventFilters, extra: Record<string, string | number | boolean | undefined> = {}) {
  const params = new URLSearchParams()
  const all: Record<string, string | number | boolean | undefined> = { ...filters, ...extra }
  for (const [k, v] of Object.entries(all)) {
    if (v !== undefined && v !== "" && v !== false) params.set(k, String(v))
  }
  const s = params.toString()
  return s ? `?${s}` : ""
}

export const eventsApi = {
  page: (filters: EventFilters, cursor: EventCursor, limit: number, init?: RequestInit) =>
    request<EventPage>(`/api/events${eventQuery(filters, { ...cursor, limit })}`, init),
  types: () => request<string[]>("/api/events/types"),
  /** Download link: every matching event as CSV (streamed by the API). */
  exportUrl: (filters: EventFilters) => `${API_URL}/api/events/export.csv${eventQuery(filters)}`,
}

// PDF report (GET /api/report.pdf, /api/containers/{id}/report.pdf).

/** Builds the report (one container, a group's, or every container) and returns it with its file name. */
export async function downloadReport(
  id?: string,
  groupId?: number,
): Promise<{ blob: Blob; filename: string }> {
  const path = id
    ? `/api/containers/${encodeURIComponent(id)}/report.pdf`
    : `/api/report.pdf${scope(groupId)}`
  let res: Response
  try {
    res = await fetch(`${API_URL}${path}`, { cache: "no-store", credentials: "include" })
  } catch {
    throw new ApiError(0, "Can't reach the Silo API", `Is it running at ${API_URL}?`)
  }
  if (!res.ok) throw await toApiError(res)
  const disposition = res.headers.get("Content-Disposition") ?? ""
  const filename = /filename="?([^";]+)"?/.exec(disposition)?.[1] ?? "silo-report.pdf"
  return { blob: await res.blob(), filename }
}

// Accounts, groups (tenants), invites, administration.

export type SiteRole = "user" | "admin"

export interface User {
  id: number
  email: string
  name: string
  role: SiteRole
  disabled: boolean
  createdAt: string
  lastLoginAt: string | null
  /** Logging in asks for a code from an authenticator app. */
  twoFactorEnabled: boolean
}

export type GroupStatus = "pending" | "active" | "rejected" | "suspended"
/** Roles inside a group. "admin" = a site admin who isn't a member. */
export type GroupRole = "owner" | "coowner" | "supervisor" | "admin"
export type Permission = "view" | "operate" | "shell" | "manageMembers" | "manageGroup"

export interface Group {
  id: number
  name: string
  description: string
  status: GroupStatus
  statusReason: string
  maxContainers: number
  maxMemory: string
  maxCpuPercent: number
  maxPids: number
  createdAt: string
  reviewedAt: string | null
  myRole: GroupRole | ""
  permissions: Permission[]
  containerCount: number
  memberCount: number
  ownerName: string | null
  ownerEmail: string | null
}

export interface GroupMember {
  groupId: number
  userId: number
  name: string
  email: string
  role: Exclude<GroupRole, "admin">
  blocked: boolean
  joinedAt: string
}

export type InviteStatus = "pending" | "accepted" | "declined" | "revoked" | "expired"

export interface Invite {
  id: number
  groupId: number
  groupName: string
  email: string
  role: "coowner" | "supervisor"
  invitedBy: number | null
  invitedByName: string | null
  status: InviteStatus
  createdAt: string
  expiresAt: string
  respondedAt: string | null
}

export interface InviteResult {
  invite: Invite
  emailSent: boolean
  emailError: string | null
  /** The invite link, to share another way than email. */
  link: string
  /** The link as a QR code (PNG data URI). */
  qrPng: string
}

/** A new link for an existing invite (the previous one stops working). */
export interface InviteLink {
  link: string
  qrPng: string
  expiresAt: string
}

export interface TwoFactorStatus {
  enabled: boolean
  enabledAt: string | null
  recoveryCodesLeft: number
}

export interface TwoFactorSetup {
  /** The secret as text, in groups of 4, for typing it into the app by hand. */
  secret: string
  otpAuthUri: string
  qrPng: string
}

/** A code from the authenticator app, or a recovery code. */
export type TwoFactorCode = { code: string } | { recoveryCode: string }

/** The password step of a login: the user, or "now the code". */
export type LoginResult = User | { twoFactorRequired: true }

export interface Membership {
  groupId: number
  groupName: string
  role: GroupMember["role"]
  blocked: boolean
}

export interface AdminUser {
  user: User
  groups: Membership[]
}

export interface Quota {
  maxContainers?: number
  maxMemory?: string
  maxCpuPercent?: number
  maxPids?: number
}

const g = (id: number) => `/api/groups/${id}`

export const authApi = {
  me: () => request<User>("/api/auth/me"),
  login: (email: string, password: string) =>
    request<LoginResult>("/api/auth/login", { method: "POST", body: json({ email, password }) }),
  /** Second step of a login with two-factor. */
  loginTwoFactor: (code: TwoFactorCode) =>
    request<User>("/api/auth/login/2fa", { method: "POST", body: json(code) }),
  twoFactor: () => request<TwoFactorStatus>("/api/auth/2fa"),
  twoFactorSetup: () => request<TwoFactorSetup>("/api/auth/2fa/setup", { method: "POST" }),
  twoFactorEnable: (code: string) =>
    request<{ recoveryCodes: string[] }>("/api/auth/2fa/enable", { method: "POST", body: json({ code }) }),
  twoFactorDisable: (code: TwoFactorCode) =>
    request<void>("/api/auth/2fa/disable", { method: "POST", body: json(code) }),
  newRecoveryCodes: (code: TwoFactorCode) =>
    request<{ recoveryCodes: string[] }>("/api/auth/2fa/recovery-codes", { method: "POST", body: json(code) }),
  signup: (email: string, name: string, password: string) =>
    request<User>("/api/auth/signup", { method: "POST", body: json({ email, name, password }) }),
  logout: () => request<void>("/api/auth/logout", { method: "POST" }),
  updateProfile: (name: string) =>
    request<User>("/api/auth/me", { method: "PATCH", body: json({ name }) }),
  changePassword: (currentPassword: string, newPassword: string) =>
    request<User>("/api/auth/password", {
      method: "POST",
      body: json({ currentPassword, newPassword }),
    }),
}

export const groupsApi = {
  /** My groups; all=true: every group (site admins). */
  list: (all = false) => request<Group[]>(`/api/groups${all ? "?all=true" : ""}`),
  get: (id: number) => request<Group>(g(id)),
  create: (name: string, description: string) =>
    request<Group>("/api/groups", { method: "POST", body: json({ name, description }) }),
  update: (id: number, body: { name?: string; description?: string }) =>
    request<Group>(g(id), { method: "PATCH", body: json(body) }),
  remove: (id: number) => request<void>(g(id), { method: "DELETE" }),
  leave: (id: number) => request<void>(`${g(id)}/leave`, { method: "POST" }),
  members: (id: number) => request<GroupMember[]>(`${g(id)}/members`),
  setRole: (id: number, userId: number, role: string) =>
    request<GroupMember[]>(`${g(id)}/members/${userId}`, { method: "PATCH", body: json({ role }) }),
  kick: (id: number, userId: number) =>
    request<void>(`${g(id)}/members/${userId}`, { method: "DELETE" }),
  block: (id: number, userId: number) =>
    request<GroupMember[]>(`${g(id)}/members/${userId}/block`, { method: "POST" }),
  unblock: (id: number, userId: number) =>
    request<void>(`${g(id)}/members/${userId}/unblock`, { method: "POST" }),
  invites: (id: number) => request<Invite[]>(`${g(id)}/invites`),
  invite: (id: number, email: string, role: string) =>
    request<InviteResult>(`${g(id)}/invites`, { method: "POST", body: json({ email, role }) }),
  /** A new link + QR code for a pending invite; the previous link stops working. */
  renewInviteLink: (id: number, inviteId: number) =>
    request<InviteLink>(`${g(id)}/invites/${inviteId}/link`, { method: "POST" }),
  revokeInvite: (id: number, inviteId: number) =>
    request<void>(`${g(id)}/invites/${inviteId}`, { method: "DELETE" }),
}

export const invitesApi = {
  mine: () => request<Invite[]>("/api/invites"),
  accept: (id: number) => request<Invite>(`/api/invites/${id}/accept`, { method: "POST" }),
  decline: (id: number) => request<Invite>(`/api/invites/${id}/decline`, { method: "POST" }),
  byToken: (token: string) => request<Invite>(`/api/invites/token/${encodeURIComponent(token)}`),
  acceptToken: (token: string) =>
    request<Invite>(`/api/invites/token/${encodeURIComponent(token)}/accept`, { method: "POST" }),
  declineToken: (token: string) =>
    request<Invite>(`/api/invites/token/${encodeURIComponent(token)}/decline`, { method: "POST" }),
}

export const adminApi = {
  users: () => request<AdminUser[]>("/api/admin/users"),
  updateUser: (id: number, body: { role?: SiteRole; disabled?: boolean; name?: string }) =>
    request<AdminUser>(`/api/admin/users/${id}`, { method: "PATCH", body: json(body) }),
  deleteUser: (id: number) => request<void>(`/api/admin/users/${id}`, { method: "DELETE" }),
  /** Turns off a user's two-factor login (lost phone). */
  resetTwoFactor: (id: number) => request<AdminUser>(`/api/admin/users/${id}/2fa`, { method: "DELETE" }),
  groups: (status?: GroupStatus) =>
    request<Group[]>(`/api/admin/groups${status ? `?status=${status}` : ""}`),
  setStatus: (id: number, status: "active" | "rejected" | "suspended", reason?: string) =>
    request<Group>(`/api/admin/groups/${id}/status`, {
      method: "POST",
      body: json({ status, reason }),
    }),
  setQuota: (id: number, quota: Quota) =>
    request<Group>(`/api/admin/groups/${id}/quota`, { method: "PATCH", body: json(quota) }),
  addMember: (id: number, email: string, role: string) =>
    request<GroupMember[]>(`/api/admin/groups/${id}/members`, {
      method: "POST",
      body: json({ email, role }),
    }),
}

export const roleLabel: Record<string, string> = {
  owner: "Owner",
  coowner: "Co-owner",
  supervisor: "Supervisor",
  admin: "Site admin",
}
