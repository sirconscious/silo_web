"use client"

import { useState } from "react"
import Link from "next/link"
import { useRouter } from "next/navigation"
import { ContainerIcon, LayersIcon, UserPlusIcon } from "lucide-react"
import { toast } from "sonner"

import { GroupReviewActions } from "@/components/admin/group-review-actions"
import { QuotaDialog } from "@/components/admin/quota-dialog"
import { ErrorCard } from "@/components/container-list"
import { GroupStatusBadge } from "@/components/groups/group-status-badge"
import { useSession } from "@/components/session-provider"
import { SimpleSelect } from "@/components/simple-select"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Skeleton } from "@/components/ui/skeleton"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { Tabs, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { usePoll } from "@/hooks/use-poll"
import { adminApi, type Group, type GroupStatus } from "@/lib/api"
import { formatRelative } from "@/lib/format"
import { toastError } from "@/lib/toast"

type Filter = GroupStatus | "all"

/** Admin: every group. Approve the pending ones, set quotas, suspend. */
export function AdminGroupsPage() {
  const session = useSession()
  const router = useRouter()
  const [filter, setFilter] = useState<Filter>("pending")
  const { data, error, reload } = usePoll(adminApi.groups, 5000)
  const all = data ?? []
  const count = (s: Filter) => (s === "all" ? all.length : all.filter((g) => g.status === s).length)
  const rows = filter === "all" ? all : all.filter((g) => g.status === filter)
  const changed = () => {
    reload()
    session.reload()
  }

  return (
    <div className="grid gap-6">
      <div>
        <h1 className="font-heading flex items-center gap-2 text-2xl font-semibold tracking-tight">
          <LayersIcon className="size-6" /> All groups
        </h1>
        <p className="text-sm text-muted-foreground">
          A new group waits here until you approve it. Its owner gets an email either way.
        </p>
      </div>
      <Tabs value={filter} onValueChange={(v) => setFilter(v as Filter)}>
        <TabsList>
          {(["pending", "active", "suspended", "rejected", "all"] as Filter[]).map((s) => (
            <TabsTrigger key={s} value={s} className="capitalize">
              {s} ({count(s)})
            </TabsTrigger>
          ))}
        </TabsList>
      </Tabs>
      {error && !data ? (
        <ErrorCard error={error} />
      ) : (
        <Card className="py-0">
          <CardContent className="px-0">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead className="pl-4">Group</TableHead>
                  <TableHead>Status</TableHead>
                  <TableHead>Owner</TableHead>
                  <TableHead>Usage</TableHead>
                  <TableHead className="pr-4 text-right">Actions</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {!data && (
                  <TableRow>
                    <TableCell colSpan={5} className="px-4">
                      <Skeleton className="h-6 w-full" />
                    </TableCell>
                  </TableRow>
                )}
                {data && rows.length === 0 && (
                  <TableRow>
                    <TableCell colSpan={5} className="py-10 text-center text-muted-foreground">
                      No {filter === "all" ? "" : filter} groups.
                    </TableCell>
                  </TableRow>
                )}
                {rows.map((g) => (
                  <TableRow key={g.id}>
                    <TableCell className="pl-4">
                      <Link href={`/groups/${g.id}`} className="font-medium hover:underline">
                        {g.name}
                      </Link>
                      <div className="max-w-72 truncate text-xs text-muted-foreground">
                        {g.description || "—"} · created {formatRelative(g.createdAt)}
                      </div>
                    </TableCell>
                    <TableCell>
                      <GroupStatusBadge status={g.status} short />
                      {g.statusReason && (
                        <div className="mt-1 max-w-48 truncate text-xs text-muted-foreground" title={g.statusReason}>
                          {g.statusReason}
                        </div>
                      )}
                    </TableCell>
                    <TableCell>
                      <div className="text-sm">{g.ownerName ?? "—"}</div>
                      <div className="text-xs text-muted-foreground">{g.ownerEmail}</div>
                    </TableCell>
                    <TableCell className="text-sm">
                      {g.containerCount}/{g.maxContainers} containers · {g.memberCount} members
                      <div className="text-xs text-muted-foreground">
                        {g.maxMemory} · {g.maxCpuPercent}% · {g.maxPids} pids
                      </div>
                    </TableCell>
                    <TableCell className="pr-4">
                      <div className="flex flex-wrap justify-end gap-1">
                        <GroupReviewActions group={g} onChanged={changed} />
                        <QuotaDialog group={g} onChanged={changed} />
                        <AddMemberDialog group={g} onChanged={changed} />
                        <Button
                          size="sm"
                          variant="ghost"
                          onClick={() => {
                            session.setScope(g.id)
                            router.push("/")
                          }}
                        >
                          <ContainerIcon /> Containers
                        </Button>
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

const roles = [
  { value: "coowner", label: "Co-owner" },
  { value: "supervisor", label: "Supervisor" },
  { value: "owner", label: "Owner (transfer)" },
]

function AddMemberDialog({ group, onChanged }: { group: Group; onChanged: () => void }) {
  const [open, setOpen] = useState(false)
  const [role, setRole] = useState("coowner")
  async function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const email = String(new FormData(e.currentTarget).get("email") ?? "")
    try {
      await adminApi.addMember(group.id, email, role)
      toast.success(`${email} added to ${group.name}`)
      setOpen(false)
      onChanged()
    } catch (err) {
      toastError("Add member", err)
    }
  }
  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger render={<Button variant="ghost" size="sm" />}>
        <UserPlusIcon /> Member
      </DialogTrigger>
      <DialogContent>
        <form onSubmit={submit} className="grid gap-4">
          <DialogHeader>
            <DialogTitle>Add a member to {group.name}</DialogTitle>
            <DialogDescription>
              Puts an existing account straight into the group, without an invitation. To remove or
              block members, open the group.
            </DialogDescription>
          </DialogHeader>
          <div className="grid gap-1.5">
            <Label htmlFor="am-email">Email of the account</Label>
            <Input id="am-email" name="email" type="email" required />
          </div>
          <div className="grid gap-1.5">
            <Label htmlFor="am-role">Role</Label>
            <SimpleSelect id="am-role" options={roles} value={role} onChange={setRole} className="w-56" />
          </div>
          <DialogFooter>
            <Button type="submit">Add</Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
