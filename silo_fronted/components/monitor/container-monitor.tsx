"use client"

import Link from "next/link"

import { CpuChart, MemoryChart, NetworkChart, PidsChart } from "@/components/monitor/charts"
import { colors } from "@/components/monitor/colors"
import type { Point } from "@/components/monitor/history"
import { Badge } from "@/components/ui/badge"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { usePoll } from "@/hooks/use-poll"
import { statsApi, type ContainerStats } from "@/lib/api"
import { formatBytes, formatRate } from "@/lib/format"

const states: Record<string, string> = {
  R: "running",
  S: "sleeping",
  D: "disk wait",
  Z: "zombie",
  T: "stopped",
  I: "idle",
}

/** Big charts and the process list (like top) of one container. */
export function ContainerMonitor({ stats: c, points }: { stats: ContainerStats; points: Point[] }) {
  const running = c.status === "running"
  return (
    <div className="grid gap-4">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="font-heading text-xl font-semibold">
          {c.hostname}{" "}
          <Link
            href={`/containers/${c.id}`}
            className="font-mono text-xs font-normal text-muted-foreground hover:underline"
          >
            {c.id}
          </Link>
        </h2>
        <div className="flex flex-wrap gap-2 text-xs">
          <Badge variant="outline">peak memory {formatBytes(c.memoryPeakBytes)}</Badge>
          <Badge variant={c.oomKills > 0 ? "destructive" : "outline"}>
            {c.oomKills} killed for memory
          </Badge>
          <Badge variant={c.cpuThrottledCount > 0 ? "secondary" : "outline"}>
            CPU throttled {c.cpuThrottledCount}×
          </Badge>
        </div>
      </div>

      {!running ? (
        <Card>
          <CardContent className="py-8 text-center text-muted-foreground">
            This container isn&apos;t running, so it uses nothing. Start it to see live usage.
          </CardContent>
        </Card>
      ) : (
        <>
          <div className="grid gap-4 lg:grid-cols-2">
            <ChartCard
              title="CPU"
              value={`${c.cpuPercent.toFixed(1)}%`}
              hint="Percent of one core. The dashed line is the limit."
              color={colors.cpu}
            >
              <CpuChart data={points} limit={c.cpuLimitPercent} />
            </ChartCard>
            <ChartCard
              title="Memory"
              value={`${formatBytes(c.memoryBytes)} / ${formatBytes(c.memoryLimitBytes)}`}
              hint={`Processes ${formatBytes(c.memoryAnonBytes)} · cache ${formatBytes(c.memoryFileBytes)} · kernel ${formatBytes(c.memoryKernelBytes)}`}
              color={colors.memory}
            >
              <MemoryChart data={points} limit={c.memoryLimitBytes} />
            </ChartCard>
            <ChartCard
              title="Network"
              value={`↓ ${formatRate(c.netRxBytesPerSec)}  ↑ ${formatRate(c.netTxBytesPerSec)}`}
              hint={`Total received ${formatBytes(c.netRxBytes)} · sent ${formatBytes(c.netTxBytes)}`}
              color={colors.rx}
            >
              <NetworkChart data={points} />
            </ChartCard>
            <ChartCard
              title="Processes"
              value={`${c.pids} / ${c.pidsLimit ?? "∞"}`}
              hint="Processes and threads counted against the limit."
              color={colors.pids}
            >
              <PidsChart data={points} limit={c.pidsLimit} />
            </ChartCard>
          </div>
          <ProcessTable id={c.id} />
        </>
      )}
    </div>
  )
}

function ChartCard({
  title,
  value,
  hint,
  color,
  children,
}: {
  title: string
  value: string
  hint: string
  color: string
  children: React.ReactNode
}) {
  return (
    <Card className="gap-2">
      <CardHeader>
        <div className="flex items-baseline justify-between gap-2">
          <CardTitle className="flex items-center gap-2">
            <span className="size-2 rounded-full" style={{ backgroundColor: color }} />
            {title}
          </CardTitle>
          <span className="text-sm font-medium tabular-nums whitespace-pre">{value}</span>
        </div>
        <CardDescription className="text-xs">{hint}</CardDescription>
      </CardHeader>
      <CardContent className="px-2">{children}</CardContent>
    </Card>
  )
}

function ProcessTable({ id }: { id: string }) {
  const { data } = usePoll(() => statsApi.one(id), 1000)
  const procs = data?.processes ?? []
  return (
    <Card className="gap-2">
      <CardHeader>
        <CardTitle>Processes</CardTitle>
        <CardDescription className="text-xs">
          Sorted by CPU. PID is the number on the host; the container sees its own numbers (PID 1 is
          its first process). The unshare line is the host-side helper that started the container.
        </CardDescription>
      </CardHeader>
      <CardContent className="px-0">
        <Table className="font-mono text-xs">
          <TableHeader>
            <TableRow>
              <TableHead className="pl-4">PID</TableHead>
              <TableHead>In container</TableHead>
              <TableHead>State</TableHead>
              <TableHead className="text-right">CPU %</TableHead>
              <TableHead className="text-right">Memory</TableHead>
              <TableHead className="text-right">Threads</TableHead>
              <TableHead className="pr-4">Command</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {procs.map((p) => (
              <TableRow key={p.pid}>
                <TableCell className="pl-4 tabular-nums">{p.pid}</TableCell>
                <TableCell className="tabular-nums">{p.containerPid ?? "host"}</TableCell>
                <TableCell title={states[p.state] ?? p.state}>
                  {states[p.state] ?? p.state}
                </TableCell>
                <TableCell
                  className="text-right tabular-nums"
                  style={{ color: p.cpuPercent > 1 ? colors.cpu : undefined }}
                >
                  {p.cpuPercent.toFixed(1)}
                </TableCell>
                <TableCell className="text-right tabular-nums">
                  {formatBytes(p.memoryBytes)}
                </TableCell>
                <TableCell className="text-right tabular-nums">{p.threads}</TableCell>
                <TableCell className="max-w-md truncate pr-4" title={p.command}>
                  {p.command}
                </TableCell>
              </TableRow>
            ))}
            {data && procs.length === 0 && (
              <TableRow>
                <TableCell colSpan={7} className="py-6 text-center text-muted-foreground">
                  No processes.
                </TableCell>
              </TableRow>
            )}
          </TableBody>
        </Table>
      </CardContent>
    </Card>
  )
}
