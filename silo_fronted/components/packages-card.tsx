"use client"

import { useEffect, useState } from "react"
import { CheckIcon, Loader2Icon, PackageIcon, PlusIcon, SearchIcon, Trash2Icon } from "lucide-react"
import { toast } from "sonner"

import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  Card,
  CardAction,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card"
import { Input } from "@/components/ui/input"
import { Separator } from "@/components/ui/separator"
import { Skeleton } from "@/components/ui/skeleton"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { ApiError, packagesApi, type PackageInfo } from "@/lib/api"
import { toastError } from "@/lib/toast"

/** The base system (same list as the API): can't be removed. */
const protectedPackages = new Set([
  "alpine-base",
  "alpine-baselayout",
  "alpine-baselayout-data",
  "alpine-keys",
  "apk-tools",
  "busybox",
  "musl",
])

/** Common tools missing from BusyBox, one click each. */
const presets: { name: string; what: string }[] = [
  { name: "bash", what: "the bash shell" },
  { name: "curl", what: "HTTP client" },
  { name: "htop", what: "process viewer" },
  { name: "vim", what: "editor" },
  { name: "nano", what: "simple editor" },
  { name: "git", what: "version control" },
  { name: "python3", what: "Python" },
  { name: "iproute2", what: "full ip / ss" },
  { name: "bind-tools", what: "dig, nslookup" },
  { name: "procps", what: "full ps, top, free" },
  { name: "coreutils", what: "GNU ls, cp, date..." },
  { name: "util-linux", what: "lsblk, more..." },
]

/**
 * Install extra commands in a running container. The image is Alpine: BusyBox
 * gives the basics, and apk installs the rest.
 */
export function PackagesCard({
  containerId,
  onChanged,
  readOnly = false,
}: {
  containerId: string
  onChanged: () => void
  /** Supervisors see the list but can't install or remove. */
  readOnly?: boolean
}) {
  const [installed, setInstalled] = useState<PackageInfo[] | null>(null)
  const [busy, setBusy] = useState<string | null>(null) // what's being installed/removed
  const [output, setOutput] = useState<string | null>(null)
  const [query, setQuery] = useState("")
  const [results, setResults] = useState<PackageInfo[] | null>(null)
  const [searching, setSearching] = useState(false)
  const [showDeps, setShowDeps] = useState(false)

  useEffect(() => {
    let cancelled = false
    packagesApi
      .list(containerId)
      .then((list) => !cancelled && setInstalled(list))
      .catch((err) => !cancelled && toastError("Load packages", err))
    return () => {
      cancelled = true
    }
  }, [containerId])

  const names = new Set(installed?.map((p) => p.name))
  const explicit = installed?.filter((p) => p.explicit) ?? []
  const deps = installed?.filter((p) => !p.explicit) ?? []

  async function change(
    label: string,
    action: () => Promise<{ output: string; installed: PackageInfo[] }>,
  ) {
    setBusy(label)
    setOutput(null)
    try {
      const result = await action()
      setInstalled(result.installed)
      setOutput(result.output)
      setResults(
        (r) =>
          r?.map((p) => ({ ...p, installed: result.installed.some((i) => i.name === p.name) })) ??
          null,
      )
      onChanged()
      return true
    } catch (err) {
      if (err instanceof ApiError && err.output) setOutput(err.output)
      toastError(label, err)
      return false
    } finally {
      setBusy(null)
    }
  }

  async function install(name: string) {
    if (await change(`Install ${name}`, () => packagesApi.install(containerId, [name]))) {
      toast.success(`Installed ${name}`)
    }
  }

  async function remove(name: string) {
    if (await change(`Remove ${name}`, () => packagesApi.remove(containerId, name))) {
      toast.success(`Removed ${name}`)
    }
  }

  async function search(e: React.FormEvent) {
    e.preventDefault()
    const q = query.trim().toLowerCase()
    if (!q) return
    setSearching(true)
    try {
      setResults(await packagesApi.search(containerId, q))
    } catch (err) {
      toastError("Search", err)
    } finally {
      setSearching(false)
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <PackageIcon className="size-4" /> Packages
        </CardTitle>
        <CardDescription>
          The container runs Alpine Linux: BusyBox gives the basic commands (ls, ps, vi, wget…).
          {readOnly
            ? " Your role can see the installed packages but not change them."
            : " Install anything else from the Alpine repositories with apk."}
        </CardDescription>
        {busy && (
          <CardAction>
            <Badge variant="secondary" className="gap-1.5">
              <Loader2Icon className="animate-spin" /> {busy}…
            </Badge>
          </CardAction>
        )}
      </CardHeader>
      <CardContent className="grid gap-5">
        {!readOnly && (
        <>
        <div className="grid gap-2">
          <p className="text-sm font-medium">Quick install</p>
          <div className="flex flex-wrap gap-2">
            {presets.map((p) => {
              const has = names.has(p.name)
              return (
                <Button
                  key={p.name}
                  variant={has ? "secondary" : "outline"}
                  size="sm"
                  disabled={has || busy !== null || installed === null}
                  onClick={() => install(p.name)}
                  title={p.what}
                >
                  {has ? <CheckIcon /> : <PlusIcon />}
                  {p.name}
                </Button>
              )
            })}
          </div>
        </div>

        <form onSubmit={search} className="flex gap-2">
          <Input
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder="Search packages, e.g. nginx, jq, openssh…"
            aria-label="Search packages"
          />
          <Button type="submit" variant="outline" disabled={searching || !query.trim()}>
            {searching ? <Loader2Icon className="animate-spin" /> : <SearchIcon />} Search
          </Button>
        </form>

        {results && (
          <div className="max-h-80 overflow-y-auto rounded-lg border">
            <Table>
              <TableBody>
                {results.length === 0 && (
                  <TableRow>
                    <TableCell className="py-6 text-center text-muted-foreground">
                      Nothing found for “{query}”.
                    </TableCell>
                  </TableRow>
                )}
                {results.map((p) => (
                  <TableRow key={p.name}>
                    <TableCell className="font-mono text-xs">
                      {p.name} <span className="text-muted-foreground">{p.version}</span>
                    </TableCell>
                    <TableCell className="text-xs whitespace-normal text-muted-foreground">
                      {p.description}
                    </TableCell>
                    <TableCell className="text-right">
                      {p.installed ? (
                        <Badge variant="secondary">
                          <CheckIcon /> installed
                        </Badge>
                      ) : (
                        <Button size="xs" disabled={busy !== null} onClick={() => install(p.name)}>
                          <PlusIcon /> Install
                        </Button>
                      )}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        )}

        {output && (
          <div className="grid gap-1.5">
            <div className="flex items-center justify-between">
              <p className="text-sm font-medium">apk output</p>
              <Button variant="ghost" size="xs" onClick={() => setOutput(null)}>
                Hide
              </Button>
            </div>
            <pre className="max-h-56 overflow-auto rounded-lg bg-[#0a0a0a] p-3 font-mono text-xs text-zinc-200">
              {output}
            </pre>
          </div>
        )}

        <Separator />
        </>
        )}

        <div className="grid gap-2">
          <div className="flex items-center justify-between">
            <p className="text-sm font-medium">
              Installed{" "}
              {installed && (
                <span className="font-normal text-muted-foreground">
                  ({explicit.length} chosen, {deps.length} base system or dependencies)
                </span>
              )}
            </p>
            {deps.length > 0 && (
              <Button variant="ghost" size="xs" onClick={() => setShowDeps((v) => !v)}>
                {showDeps ? "Hide" : "Show"} dependencies
              </Button>
            )}
          </div>
          {installed === null ? (
            <Skeleton className="h-24 w-full" />
          ) : (
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Package</TableHead>
                  <TableHead>Version</TableHead>
                  <TableHead className="text-right">Action</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {[...explicit, ...(showDeps ? deps : [])].map((p) => (
                  <TableRow key={p.name}>
                    <TableCell className="font-mono text-xs">
                      {p.name}
                      {!p.explicit && (
                        <Badge variant="outline" className="ml-2">
                          dependency
                        </Badge>
                      )}
                    </TableCell>
                    <TableCell className="font-mono text-xs text-muted-foreground">
                      {p.version}
                    </TableCell>
                    <TableCell className="text-right">
                      {p.explicit && protectedPackages.has(p.name) && (
                        <Badge variant="outline">base system</Badge>
                      )}
                      {p.explicit && !protectedPackages.has(p.name) && !readOnly && (
                        <Button
                          variant="ghost"
                          size="xs"
                          disabled={
                            busy !== null || p.name === "alpine-base" || p.name === "busybox"
                          }
                          onClick={() => remove(p.name)}
                        >
                          <Trash2Icon /> Remove
                        </Button>
                      )}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </div>
      </CardContent>
    </Card>
  )
}
