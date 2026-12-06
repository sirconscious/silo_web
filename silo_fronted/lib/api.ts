// Client for the Silo API (Silo.Api). Every call runs in the browser; the API
// allows CORS from http://localhost:3000.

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
    /** apk's output, when a package operation failed (422). */
    public output?: string,
  ) {
    super(detail ? `${title}: ${detail}` : title)
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let res: Response
  try {
    res = await fetch(`${API_URL}${path}`, {
      ...init,
      headers: init?.body ? { "Content-Type": "application/json" } : undefined,
      cache: "no-store",
    })
  } catch {
    throw new ApiError(0, "Can't reach the Silo API", `Is it running at ${API_URL}?`)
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
  try {
    const body = await res.json()
    title = body.title ?? title
    detail = body.detail ?? undefined
    output = body.output ?? undefined
    // ASP.NET validation problems: { errors: { field: [messages] } }
    if (!detail && body.errors) {
      detail = Object.values(body.errors as Record<string, string[]>)
        .flat()
        .join(" ")
    }
  } catch {
    // body wasn't JSON
  }
  return new ApiError(res.status, title, detail, output)
}

const json = (body: unknown) => JSON.stringify(body)

export const api = {
  health: () => request<Health>("/api/health"),
  list: () => request<Container[]>("/api/containers"),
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
  all: () => request<StatsSnapshot>("/api/stats"),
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

/** Builds the report (every container, or one) and returns it with its file name. */
export async function downloadReport(id?: string): Promise<{ blob: Blob; filename: string }> {
  const path = id ? `/api/containers/${encodeURIComponent(id)}/report.pdf` : "/api/report.pdf"
  let res: Response
  try {
    res = await fetch(`${API_URL}${path}`, { cache: "no-store" })
  } catch {
    throw new ApiError(0, "Can't reach the Silo API", `Is it running at ${API_URL}?`)
  }
  if (!res.ok) throw await toApiError(res)
  const disposition = res.headers.get("Content-Disposition") ?? ""
  const filename = /filename="?([^";]+)"?/.exec(disposition)?.[1] ?? "silo-report.pdf"
  return { blob: await res.blob(), filename }
}
