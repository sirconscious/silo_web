"use client"

import { useEffect, useState } from "react"
import Link from "next/link"
import { usePathname, useRouter, useSearchParams } from "next/navigation"
import {
  ChevronsLeftIcon,
  ChevronsRightIcon,
  DownloadIcon,
  RefreshCwIcon,
  ScrollTextIcon,
  SearchIcon,
  XIcon,
} from "lucide-react"

import { ErrorCard } from "@/components/container-list"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { Input } from "@/components/ui/input"
import {
  Pagination,
  PaginationContent,
  PaginationItem,
  PaginationLink,
  PaginationNext,
  PaginationPrevious,
} from "@/components/ui/pagination"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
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
import { NoGroup } from "@/components/groups/group-notice"
import { useSession } from "@/components/session-provider"
import { api, eventsApi, type EventCursor, type EventFilters, type EventPage } from "@/lib/api"
import { formatDateTime } from "@/lib/format"
import { cn } from "@/lib/utils"

const PAGE_SIZES = [25, 50, 100, 200]
const ALL = "all"

/**
 * Every container's events, one page at a time. The API does the paging
 * (cursor on the event id), the filtering and the counting; the page only
 * holds the current page. Filters and position live in the URL, so a page
 * can be reloaded or shared.
 */
export function LogsPage() {
  const { scope } = useSession()
  if (scope === null) return <NoGroup />
  return <Logs />
}

function Logs() {
  const { groupId, scope } = useSession()
  const params = useSearchParams()
  const router = useRouter()
  const pathname = usePathname()

  const filters: EventFilters = {
    groupId,
    containerId: params.get("containerId") ?? undefined,
    type: params.get("type") ?? undefined,
    from: dayStart(params.get("from")),
    to: dayStart(params.get("to"), 1),
    q: params.get("q") ?? undefined,
  }
  const cursor: EventCursor = {
    before: num(params.get("before")),
    after: num(params.get("after")),
    last: params.get("last") === "1" || undefined,
  }
  const size = PAGE_SIZES.includes(Number(params.get("size"))) ? Number(params.get("size")) : 50

  // Everything that picks the page; a new key loads a new page.
  const key = JSON.stringify([filters, cursor, size])
  const [result, setResult] = useState<{ key: string; page?: EventPage; error?: unknown }>()
  const [reloads, setReloads] = useState(0)
  useEffect(() => {
    const abort = new AbortController()
    const [f, c, s] = JSON.parse(key) as [EventFilters, EventCursor, number]
    eventsApi
      .page(f, c, s, { signal: abort.signal })
      .then((page) => setResult({ key, page }))
      .catch((error) => {
        if (!abort.signal.aborted) setResult({ key, error })
      })
    return () => abort.abort()
  }, [key, reloads])
  const loading = result?.key !== key
  const page = result?.page

  const { data: containers } = usePoll(() => api.list(groupId), 10000)
  const { data: types } = usePoll(eventsApi.types, 10000)

  /** Changes some URL params; any filter change goes back to the newest page. */
  function update(changes: Record<string, string | undefined>, keepCursor = false) {
    const next = new URLSearchParams(params)
    if (!keepCursor) for (const k of ["before", "after", "last"]) next.delete(k)
    for (const [k, v] of Object.entries(changes)) {
      if (v) next.set(k, v)
      else next.delete(k)
    }
    const s = next.toString()
    router.replace(s ? `${pathname}?${s}` : pathname, { scroll: false })
  }
  const go = (c: Record<string, string | undefined>) =>
    update({ before: undefined, after: undefined, last: undefined, ...c }, true)

  const hasFilters = ["containerId", "type", "from", "to", "q"].some((k) => params.get(k))
  const first = page?.items[0]
  const lastItem = page?.items.at(-1)
  const pageCount = page ? Math.max(1, Math.ceil(page.total / size)) : 1
  const pageNumber = page ? Math.min(pageCount, Math.floor(page.offset / size) + 1) : 1

  const containerItems = [
    { value: ALL, label: "All containers" },
    ...(containers ?? []).map((c) => ({ value: c.id, label: c.hostname })),
  ]
  const typeItems = [
    { value: ALL, label: "All types" },
    ...(types ?? []).map((t) => ({ value: t, label: t })),
  ]

  return (
    <div className="grid gap-6">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="font-heading flex items-center gap-2 text-2xl font-semibold tracking-tight">
            <ScrollTextIcon className="size-6" /> Logs
          </h1>
          <p className="text-sm text-muted-foreground">
            Events of {scope === "all" ? "every container of every group" : "the group's containers"}, newest first.
            {page && ` ${page.total.toLocaleString()} matching.`}
          </p>
        </div>
        <div className="flex gap-2">
          <Button variant="outline" onClick={() => setReloads((n) => n + 1)} disabled={loading}>
            <RefreshCwIcon className={cn(loading && "animate-spin")} />
            Refresh
          </Button>
          <Button
            nativeButton={false}
            render={<a href={eventsApi.exportUrl(filters)} download />}
            disabled={!page?.total}
          >
            <DownloadIcon />
            Export CSV
          </Button>
        </div>
      </div>

      <Card>
        <CardContent className="flex flex-wrap items-end gap-3">
          <SearchInput value={params.get("q") ?? ""} onCommit={(q) => update({ q })} />
          <Field label="Container">
            <Select
              items={containerItems}
              value={params.get("containerId") ?? ALL}
              onValueChange={(v) => update({ containerId: v === ALL ? undefined : (v as string) })}
            >
              <SelectTrigger className="w-44">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {containerItems.map((i) => (
                  <SelectItem key={i.value} value={i.value}>
                    {i.label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          <Field label="Type">
            <Select
              items={typeItems}
              value={params.get("type") ?? ALL}
              onValueChange={(v) => update({ type: v === ALL ? undefined : (v as string) })}
            >
              <SelectTrigger className="w-36">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {typeItems.map((i) => (
                  <SelectItem key={i.value} value={i.value}>
                    {i.label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          <Field label="From">
            <Input
              type="date"
              className="w-38"
              value={params.get("from") ?? ""}
              max={params.get("to") ?? undefined}
              onChange={(e) => update({ from: e.target.value })}
            />
          </Field>
          <Field label="To">
            <Input
              type="date"
              className="w-38"
              value={params.get("to") ?? ""}
              min={params.get("from") ?? undefined}
              onChange={(e) => update({ to: e.target.value })}
            />
          </Field>
          {hasFilters && (
            <Button
              variant="ghost"
              onClick={() =>
                update({ containerId: undefined, type: undefined, from: undefined, to: undefined, q: undefined })
              }
            >
              <XIcon />
              Clear
            </Button>
          )}
        </CardContent>
      </Card>

      {result?.error && !loading ? (
        <ErrorCard error={result.error} />
      ) : (
        <Card className="py-0">
          <CardContent className="px-0">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead className="pl-4">Time</TableHead>
                  <TableHead>Container</TableHead>
                  <TableHead>Type</TableHead>
                  <TableHead className="pr-4">Message</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody className={cn(loading && page && "opacity-60")}>
                {loading && !page &&
                  Array.from({ length: 8 }, (_, i) => (
                    <TableRow key={i}>
                      <TableCell colSpan={4} className="px-4">
                        <Skeleton className="h-6 w-full" />
                      </TableCell>
                    </TableRow>
                  ))}
                {page?.items.length === 0 && (
                  <TableRow>
                    <TableCell colSpan={4} className="py-10 text-center text-muted-foreground">
                      {hasFilters ? "No events match these filters." : "No events yet."}
                    </TableCell>
                  </TableRow>
                )}
                {page?.items.map((e) => (
                  <TableRow key={e.id}>
                    <TableCell className="pl-4 whitespace-nowrap text-muted-foreground">
                      {formatDateTime(e.createdAt)}
                    </TableCell>
                    <TableCell className="whitespace-nowrap">
                      <Link href={`/containers/${e.containerId}`} className="hover:underline">
                        {e.hostname || e.containerId}
                      </Link>
                    </TableCell>
                    <TableCell>
                      <Badge
                        variant="secondary"
                        className="cursor-pointer font-mono"
                        onClick={() => update({ type: e.type })}
                        title="Show only this type"
                      >
                        {e.type}
                      </Badge>
                    </TableCell>
                    <TableCell className="pr-4 whitespace-normal break-all">{e.message}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </CardContent>
        </Card>
      )}

      {page && page.total > 0 && (
        <div className="flex flex-wrap items-center justify-between gap-3 text-sm text-muted-foreground">
          <span>
            {(page.offset + 1).toLocaleString()}–{(page.offset + page.items.length).toLocaleString()} of{" "}
            {page.total.toLocaleString()} · page {pageNumber} of {pageCount}
          </span>
          <Pagination className="mx-0 w-auto text-foreground">
            <PaginationContent>
              <PaginationItem>
                <PageLink
                  label="First page"
                  disabled={!page.hasNewer}
                  onClick={() => go({})}
                >
                  <ChevronsLeftIcon />
                </PageLink>
              </PaginationItem>
              <PaginationItem>
                <PaginationPrevious
                  text="Newer"
                  href="#"
                  aria-disabled={!page.hasNewer}
                  className={cn(!page.hasNewer && "pointer-events-none opacity-50")}
                  onClick={(ev) => {
                    ev.preventDefault()
                    if (first) go({ after: String(first.id) })
                  }}
                />
              </PaginationItem>
              <PaginationItem>
                <PaginationNext
                  text="Older"
                  href="#"
                  aria-disabled={!page.hasOlder}
                  className={cn(!page.hasOlder && "pointer-events-none opacity-50")}
                  onClick={(ev) => {
                    ev.preventDefault()
                    if (lastItem) go({ before: String(lastItem.id) })
                  }}
                />
              </PaginationItem>
              <PaginationItem>
                <PageLink
                  label="Last page"
                  disabled={!page.hasOlder}
                  onClick={() => go({ last: "1" })}
                >
                  <ChevronsRightIcon />
                </PageLink>
              </PaginationItem>
            </PaginationContent>
          </Pagination>
          <div className="flex items-center gap-2">
            <span>Rows</span>
            <Select
              value={String(size)}
              onValueChange={(v) => update({ size: v === "50" ? undefined : (v as string) })}
            >
              <SelectTrigger size="sm" className="w-20">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {PAGE_SIZES.map((s) => (
                  <SelectItem key={s} value={String(s)}>
                    {s}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
        </div>
      )}
    </div>
  )
}

function PageLink({
  label,
  disabled,
  onClick,
  children,
}: {
  label: string
  disabled: boolean
  onClick: () => void
  children: React.ReactNode
}) {
  return (
    <PaginationLink
      href="#"
      aria-label={label}
      title={label}
      aria-disabled={disabled}
      className={cn(disabled && "pointer-events-none opacity-50")}
      onClick={(ev) => {
        ev.preventDefault()
        onClick()
      }}
    >
      {children}
    </PaginationLink>
  )
}

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <label className="grid gap-1.5 text-xs font-medium text-muted-foreground">
      {label}
      {children}
    </label>
  )
}

/** Text search, sent to the API 300 ms after the user stops typing. */
function SearchInput({ value, onCommit }: { value: string; onCommit: (q: string | undefined) => void }) {
  const [text, setText] = useState(value)
  // Follow the URL when it changes from elsewhere (Clear, back button).
  const [seen, setSeen] = useState(value)
  if (value !== seen) {
    setSeen(value)
    setText(value)
  }
  useEffect(() => {
    if (text.trim() === value) return
    const timer = setTimeout(() => onCommit(text.trim() || undefined), 300)
    return () => clearTimeout(timer)
  }, [text, value, onCommit])

  return (
    <Field label="Search">
      <div className="relative">
        <SearchIcon className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" />
        <Input
          className="w-64 pl-8"
          placeholder="Message or hostname"
          value={text}
          onChange={(e) => setText(e.target.value)}
        />
      </div>
    </Field>
  )
}

function num(v: string | null) {
  const n = Number(v)
  return v && Number.isSafeInteger(n) ? n : undefined
}

/** "2026-12-12" -> that local midnight (plus `addDays`) as an ISO timestamp. */
function dayStart(day: string | null, addDays = 0) {
  if (!day || !/^\d{4}-\d{2}-\d{2}$/.test(day)) return undefined
  const [y, m, d] = day.split("-").map(Number)
  return new Date(y, m - 1, d + addDays).toISOString()
}
