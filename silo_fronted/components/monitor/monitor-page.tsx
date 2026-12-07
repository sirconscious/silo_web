"use client"

import Link from "next/link"
import { usePathname, useRouter, useSearchParams } from "next/navigation"
import { ActivityIcon, ArrowDownIcon, ArrowUpIcon, CpuIcon, MemoryStickIcon } from "lucide-react"

import { colors } from "@/components/monitor/colors"
import { useHistory, type Point } from "@/components/monitor/history"
import { Meter } from "@/components/monitor/meter"
import { Sparkline } from "@/components/monitor/charts"
import { ContainerMonitor } from "@/components/monitor/container-monitor"
import { ErrorCard } from "@/components/container-list"
import { NoGroup } from "@/components/groups/group-notice"
import { useSession } from "@/components/session-provider"
import { StatusBadge } from "@/components/status-badge"
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card"
import { Skeleton } from "@/components/ui/skeleton"
import { usePoll } from "@/hooks/use-poll"
import { statsApi, type ContainerStats, type HostStats } from "@/lib/api"
import { formatBytes, formatRate } from "@/lib/format"
import { cn } from "@/lib/utils"

/** Live usage of the host and every container, refreshed every second. */
export function MonitorPage() {
  const { scope } = useSession()
  if (scope === null) return <NoGroup />
  return <Monitor />
}

function Monitor() {
  const { groupId } = useSession()
  const { data, error } = usePoll(() => statsApi.all(groupId), 1000)
  const { history, hostCpu } = useHistory(data)
  const params = useSearchParams()
  const router = useRouter()
  const pathname = usePathname()

  const containers = [...(data?.containers ?? [])].sort(
    (a, b) =>
      Number(b.status === "running") - Number(a.status === "running") ||
      b.cpuPercent - a.cpuPercent,
  )
  const selectedId = params.get("id") ?? containers.find((c) => c.status === "running")?.id
  const selected = containers.find((c) => c.id === selectedId)

  function select(id: string) {
    router.replace(`${pathname}?id=${id}`, { scroll: false })
  }

  return (
    <div className="grid gap-6">
      <div>
        <h1 className="font-heading flex items-center gap-2 text-2xl font-semibold tracking-tight">
          <ActivityIcon className="size-6" /> Monitor
        </h1>
        <p className="text-sm text-muted-foreground">
          What the containers really use, live (every second). Limits are shown for comparison.
        </p>
      </div>

      {error && !data ? (
        <ErrorCard error={error} />
      ) : !data ? (
        <Skeleton className="h-32 w-full" />
      ) : (
        <>
          <HostCard
            host={data.host}
            cpu={hostCpu}
            running={containers.filter((c) => c.status === "running").length}
          />

          {containers.length === 0 ? (
            <Card>
              <CardContent className="py-10 text-center text-muted-foreground">
                No containers.{" "}
                <Link href="/" className="underline">
                  Create one
                </Link>{" "}
                to see it here.
              </CardContent>
            </Card>
          ) : (
            <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
              {containers.map((c) => (
                <ContainerCard
                  key={c.id}
                  c={c}
                  points={history[c.id] ?? []}
                  selected={c.id === selected?.id}
                  onSelect={() => select(c.id)}
                />
              ))}
            </div>
          )}

          {selected && <ContainerMonitor stats={selected} points={history[selected.id] ?? []} />}
        </>
      )}
    </div>
  )
}

function HostCard({
  host,
  cpu,
  running,
}: {
  host: HostStats
  cpu: { t: number; cpu: number }[]
  running: number
}) {
  return (
    <Card>
      <CardContent className="grid gap-6 sm:grid-cols-[1fr_1fr_auto]">
        <div className="grid gap-1.5">
          <div className="flex items-center justify-between text-sm">
            <span className="flex items-center gap-1.5 font-medium">
              <CpuIcon className="size-4" /> Host CPU
            </span>
            <span className="tabular-nums">
              {host.cpuPercent.toFixed(1)}%{" "}
              <span className="text-muted-foreground">of {host.cpuCount} cores</span>
            </span>
          </div>
          <Meter value={host.cpuPercent} max={100} color={colors.cpu} />
          <Sparkline data={cpu} dataKey="cpu" color={colors.cpu} max={100} />
        </div>
        <div className="grid content-start gap-1.5">
          <div className="flex items-center justify-between text-sm">
            <span className="flex items-center gap-1.5 font-medium">
              <MemoryStickIcon className="size-4" /> Host memory
            </span>
            <span className="tabular-nums">
              {formatBytes(host.memoryUsedBytes)}{" "}
              <span className="text-muted-foreground">of {formatBytes(host.memoryTotalBytes)}</span>
            </span>
          </div>
          <Meter value={host.memoryUsedBytes} max={host.memoryTotalBytes} color={colors.memory} />
        </div>
        <dl className="grid grid-cols-2 gap-x-6 gap-y-1 text-sm sm:grid-cols-1">
          <div>
            <dt className="text-xs text-muted-foreground">Load (1/5/15 min)</dt>
            <dd className="tabular-nums">
              {host.loadAverage.map((l) => l.toFixed(2)).join(" · ")}
            </dd>
          </div>
          <div>
            <dt className="text-xs text-muted-foreground">Running containers</dt>
            <dd className="tabular-nums">{running}</dd>
          </div>
        </dl>
      </CardContent>
    </Card>
  )
}

function ContainerCard({
  c,
  points,
  selected,
  onSelect,
}: {
  c: ContainerStats
  points: Point[]
  selected: boolean
  onSelect: () => void
}) {
  const running = c.status === "running"
  return (
    <button type="button" onClick={onSelect} className="text-left">
      <Card
        className={cn(
          "h-full gap-3 transition-shadow hover:ring-foreground/30",
          selected && "ring-2 ring-primary hover:ring-primary",
          !running && "opacity-60",
        )}
      >
        <CardHeader className="flex items-center justify-between gap-2">
          <CardTitle className="truncate">{c.hostname}</CardTitle>
          <StatusBadge status={c.status} />
        </CardHeader>
        <CardContent className="grid gap-2.5 text-xs">
          <Row label="CPU" value={`${c.cpuPercent.toFixed(1)}% / ${c.cpuLimitPercent}%`}>
            <Meter value={c.cpuPercent} max={c.cpuLimitPercent} color={colors.cpu} />
          </Row>
          <Row
            label="Memory"
            value={`${formatBytes(c.memoryBytes)} / ${formatBytes(c.memoryLimitBytes)}`}
          >
            <Meter value={c.memoryBytes} max={c.memoryLimitBytes} color={colors.memory} />
          </Row>
          <Row label="Processes" value={`${c.pids} / ${c.pidsLimit ?? "∞"}`}>
            <Meter value={c.pids} max={c.pidsLimit} color={colors.pids} />
          </Row>
          <div className="flex justify-between text-muted-foreground tabular-nums">
            <span className="flex items-center gap-1">
              <ArrowDownIcon className="size-3" style={{ color: colors.rx }} />{" "}
              {formatRate(c.netRxBytesPerSec)}
            </span>
            <span className="flex items-center gap-1">
              <ArrowUpIcon className="size-3" style={{ color: colors.tx }} />{" "}
              {formatRate(c.netTxBytesPerSec)}
            </span>
          </div>
          {running && (
            <Sparkline data={points} dataKey="cpu" color={colors.cpu} max={c.cpuLimitPercent} />
          )}
        </CardContent>
      </Card>
    </button>
  )
}

function Row({
  label,
  value,
  children,
}: {
  label: string
  value: string
  children: React.ReactNode
}) {
  return (
    <div className="grid gap-1">
      <div className="flex justify-between">
        <span className="text-muted-foreground">{label}</span>
        <span className="tabular-nums">{value}</span>
      </div>
      {children}
    </div>
  )
}
