"use client"

import Link from "next/link"
import { useParams, useRouter } from "next/navigation"
import { ActivityIcon, ArrowLeftIcon } from "lucide-react"

import { ContainerActions } from "@/components/container-actions"
import { ExportPdfButton } from "@/components/export-pdf-button"
import { PackagesCard } from "@/components/packages-card"
import { ErrorCard } from "@/components/container-list"
import { useSession } from "@/components/session-provider"
import { StatusBadge } from "@/components/status-badge"
import { Badge } from "@/components/ui/badge"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { Skeleton } from "@/components/ui/skeleton"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { usePoll } from "@/hooks/use-poll"
import { api, type Container } from "@/lib/api"
import { formatDateTime, formatRelative } from "@/lib/format"

export function ContainerDetails() {
  const { id } = useParams<{ id: string }>()
  const { can } = useSession()
  const router = useRouter()
  const container = usePoll(() => api.get(id))
  const events = usePoll(() => api.events(id, 100))
  const reload = () => {
    container.reload()
    events.reload()
  }

  return (
    <div className="grid gap-6">
      <div className="flex items-center justify-between">
        <Link
          href="/"
          className="flex w-fit items-center gap-1 text-sm text-muted-foreground hover:text-foreground"
        >
          <ArrowLeftIcon className="size-4" /> All containers
        </Link>
        <Link
          href={`/monitor?id=${id}`}
          className="flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground"
        >
          <ActivityIcon className="size-4" /> Live usage
        </Link>
      </div>

      {container.error && !container.data ? (
        <ErrorCard error={container.error} />
      ) : !container.data ? (
        <Skeleton className="h-48 w-full" />
      ) : (
        <Overview c={container.data} onChanged={reload} onDeleted={() => router.push("/")} />
      )}

      {container.data?.status === "running" && (
        <PackagesCard
          key={`${id}-${container.data.startedAt}`}
          containerId={id}
          onChanged={events.reload}
          readOnly={!can("operate", container.data.groupId)}
        />
      )}

      {container.data && (
        <Card>
          <CardHeader>
            <CardTitle>Event log</CardTitle>
            <CardDescription>Newest first, last 100 events.</CardDescription>
          </CardHeader>
          <CardContent className="px-0">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead className="pl-4">Time</TableHead>
                  <TableHead>Type</TableHead>
                  <TableHead className="pr-4">Message</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {events.loading && (
                  <TableRow>
                    <TableCell colSpan={3} className="px-4">
                      <Skeleton className="h-6 w-full" />
                    </TableCell>
                  </TableRow>
                )}
                {events.data?.length === 0 && (
                  <TableRow>
                    <TableCell colSpan={3} className="py-8 text-center text-muted-foreground">
                      No events yet.
                    </TableCell>
                  </TableRow>
                )}
                {events.data?.map((e) => (
                  <TableRow key={e.id}>
                    <TableCell
                      className="pl-4 whitespace-nowrap text-muted-foreground"
                      title={formatDateTime(e.createdAt)}
                    >
                      {formatDateTime(e.createdAt)}
                    </TableCell>
                    <TableCell>
                      <Badge variant="secondary" className="font-mono">
                        {e.type}
                      </Badge>
                    </TableCell>
                    <TableCell className="pr-4 whitespace-normal">{e.message}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </CardContent>
        </Card>
      )}
    </div>
  )
}

function Overview({
  c,
  onChanged,
  onDeleted,
}: {
  c: Container
  onChanged: () => void
  onDeleted: () => void
}) {
  const facts: [string, React.ReactNode][] = [
    [
      "ID",
      <span key="id" className="font-mono">
        {c.id}
      </span>,
    ],
    [
      "IP",
      <span key="ip" className="font-mono">
        {c.ip}
      </span>,
    ],
    ["Memory", c.memory],
    ["CPU", `${c.cpuPercent}%`],
    ["Max processes", c.maxPids],
    ["Created", formatDateTime(c.createdAt)],
    [
      "Started",
      c.startedAt ? `${formatDateTime(c.startedAt)} (${formatRelative(c.startedAt)})` : "—",
    ],
    ["Stopped", formatDateTime(c.stoppedAt)],
  ]

  return (
    <Card>
      <CardHeader className="flex flex-wrap items-start justify-between gap-4">
        <div className="grid gap-1">
          <CardTitle className="flex items-center gap-3 text-2xl">
            {c.hostname} <StatusBadge status={c.status} />
          </CardTitle>
          <CardDescription>
            Alpine container in{" "}
            <Link href={`/groups/${c.groupId}`} className="underline-offset-4 hover:underline">
              {c.groupName}
            </Link>{" "}
            · updated {formatRelative(c.updatedAt)}
          </CardDescription>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <ExportPdfButton containerId={c.id} />
          <ContainerActions
            container={c}
            onChanged={onChanged}
            onDeleted={onDeleted}
            size="default"
          />
        </div>
      </CardHeader>
      <CardContent>
        <dl className="grid grid-cols-2 gap-x-6 gap-y-4 sm:grid-cols-4">
          {facts.map(([label, value]) => (
            <div key={label} className="grid gap-0.5">
              <dt className="text-xs text-muted-foreground">{label}</dt>
              <dd className="text-sm">{value}</dd>
            </div>
          ))}
        </dl>
      </CardContent>
    </Card>
  )
}
