"use client"

import Link from "next/link"
import { BoxIcon, RefreshCwIcon } from "lucide-react"

import { ContainerActions } from "@/components/container-actions"
import { CreateContainerDialog } from "@/components/create-container-dialog"
import { ExportPdfButton } from "@/components/export-pdf-button"
import { GroupStatusNotice, NoGroup } from "@/components/groups/group-notice"
import { useSession } from "@/components/session-provider"
import { StatusBadge } from "@/components/status-badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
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
import { api, ApiError } from "@/lib/api"
import { formatRelative } from "@/lib/format"

export function ContainerList() {
  const session = useSession()
  if (session.scope === null) return <NoGroup />
  return <Containers />
}

function Containers() {
  const { scope, group, groupId, groups, can, reload: reloadSession } = useSession()
  const all = scope === "all"
  const { data, error, loading, reload: reloadList } = usePoll(() => api.list(groupId))
  const reload = () => {
    reloadList()
    reloadSession() // container counts of the groups
  }
  const counts = {
    running: data?.filter((c) => c.status === "running").length ?? 0,
    total: data?.length ?? 0,
  }

  return (
    <div className="grid gap-6">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="font-heading text-2xl font-semibold tracking-tight">
            Containers{all ? " of every group" : group ? ` · ${group.name}` : ""}
          </h1>
          <p className="text-sm text-muted-foreground">
            {data ? `${counts.running} running of ${counts.total}` : " "}
          </p>
        </div>
        <div className="flex gap-2">
          <Button variant="ghost" size="icon" onClick={reload} aria-label="Refresh">
            <RefreshCwIcon />
          </Button>
          <ExportPdfButton groupId={groupId} />
          {can("operate") && (
            <CreateContainerDialog
              onCreated={reload}
              group={group}
              choices={all ? groups.filter((g) => g.status === "active") : []}
              disabled={!all && group?.status !== "active"}
            />
          )}
        </div>
      </div>

      <GroupStatusNotice group={group} />

      {error && !data ? (
        <ErrorCard error={error} />
      ) : (
        <Card className="py-0">
          <CardContent className="px-0">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead className="pl-4">Name</TableHead>
                  {all && <TableHead>Group</TableHead>}
                  <TableHead>Status</TableHead>
                  <TableHead>IP</TableHead>
                  <TableHead>Memory</TableHead>
                  <TableHead>CPU</TableHead>
                  <TableHead className="hidden xl:table-cell">PIDs</TableHead>
                  <TableHead className="hidden xl:table-cell">Created</TableHead>
                  <TableHead className="pr-4 text-right">Actions</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {loading &&
                  Array.from({ length: 3 }).map((_, i) => (
                    <TableRow key={i}>
                      <TableCell colSpan={9} className="px-4">
                        <Skeleton className="h-6 w-full" />
                      </TableCell>
                    </TableRow>
                  ))}
                {data?.length === 0 && (
                  <TableRow>
                    <TableCell colSpan={9} className="py-12 text-center text-muted-foreground">
                      <BoxIcon className="mx-auto mb-2 size-6" />
                      {can("operate") ? "No containers yet. Create one to get started." : "No containers yet."}
                    </TableCell>
                  </TableRow>
                )}
                {data?.map((c) => (
                  <TableRow key={c.id}>
                    <TableCell className="pl-4">
                      <Link href={`/containers/${c.id}`} className="font-medium hover:underline">
                        {c.hostname}
                      </Link>
                      <div className="font-mono text-xs text-muted-foreground">{c.id}</div>
                    </TableCell>
                    {all && (
                      <TableCell>
                        <Link href={`/groups/${c.groupId}`} className="text-sm hover:underline">
                          {c.groupName}
                        </Link>
                      </TableCell>
                    )}
                    <TableCell>
                      <StatusBadge status={c.status} />
                    </TableCell>
                    <TableCell className="font-mono text-xs">{c.ip}</TableCell>
                    <TableCell>{c.memory}</TableCell>
                    <TableCell>{c.cpuPercent}%</TableCell>
                    <TableCell className="hidden xl:table-cell">{c.maxPids}</TableCell>
                    <TableCell className="hidden text-muted-foreground xl:table-cell" title={c.createdAt}>
                      {formatRelative(c.createdAt)}
                    </TableCell>
                    <TableCell className="pr-4">
                      <div className="flex justify-end">
                        <ContainerActions container={c} onChanged={reload} />
                      </div>
                    </TableCell>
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

export function ErrorCard({ error }: { error: unknown }) {
  const title = error instanceof ApiError ? error.title : "Something went wrong"
  const detail = error instanceof ApiError ? error.detail : String(error)
  // Worth waiting for: the API is down (0) or failing (5xx). A 404 won't fix itself.
  const retrying = !(error instanceof ApiError) || error.status === 0 || error.status >= 500
  return (
    <Card>
      <CardContent className="grid gap-1 py-6 text-center">
        <p className="font-medium text-destructive">{title}</p>
        {detail && <p className="text-sm text-muted-foreground">{detail}</p>}
        {retrying && <p className="text-xs text-muted-foreground">Retrying every few seconds.</p>}
      </CardContent>
    </Card>
  )
}
