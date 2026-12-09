"use client"

import { useState } from "react"
import Link from "next/link"
import { BanIcon, CheckIcon, ShieldIcon, ShieldOffIcon, Trash2Icon, UsersIcon } from "lucide-react"
import { toast } from "sonner"

import { ErrorCard } from "@/components/container-list"
import { useSession } from "@/components/session-provider"
import { SimpleSelect } from "@/components/simple-select"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { Input } from "@/components/ui/input"
import { Skeleton } from "@/components/ui/skeleton"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { usePoll } from "@/hooks/use-poll"
import { adminApi, roleLabel, type AdminUser, type SiteRole } from "@/lib/api"
import { formatDateTime, formatRelative } from "@/lib/format"
import { toastError } from "@/lib/toast"

const roleOptions = [
  { value: "user", label: "User" },
  { value: "admin", label: "Admin" },
]

/** Admin: every account, its groups, role and status. */
export function AdminUsersPage() {
  const { user: me } = useSession()
  const { data, error, reload } = usePoll(adminApi.users, 10000)
  const [filter, setFilter] = useState("")
  const [deleting, setDeleting] = useState<AdminUser | null>(null)
  const [resetting, setResetting] = useState<AdminUser | null>(null)

  async function update(u: AdminUser, body: { role?: SiteRole; disabled?: boolean }, done: string) {
    try {
      await adminApi.updateUser(u.user.id, body)
      toast.success(done)
      reload()
    } catch (err) {
      toastError("Update user", err)
    }
  }

  const q = filter.trim().toLowerCase()
  const rows = (data ?? []).filter(
    (u) => !q || u.user.email.includes(q) || u.user.name.toLowerCase().includes(q),
  )

  return (
    <div className="grid gap-6">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="font-heading flex items-center gap-2 text-2xl font-semibold tracking-tight">
            <ShieldIcon className="size-6" /> Users
          </h1>
          <p className="text-sm text-muted-foreground">
            {data ? `${data.length} accounts. ` : ""}Disabling an account logs it out at once.
          </p>
        </div>
        <Input
          placeholder="Search name or email"
          value={filter}
          onChange={(e) => setFilter(e.target.value)}
          className="w-64"
        />
      </div>
      {error && !data ? (
        <ErrorCard error={error} />
      ) : (
        <Card className="py-0">
          <CardContent className="px-0">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead className="pl-4">User</TableHead>
                  <TableHead>Site role</TableHead>
                  <TableHead>Groups</TableHead>
                  <TableHead className="hidden lg:table-cell">Last login</TableHead>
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
                {rows.map((u) => {
                  const self = u.user.id === me.id
                  return (
                    <TableRow key={u.user.id} className={u.user.disabled ? "opacity-60" : undefined}>
                      <TableCell className="pl-4">
                        <div className="flex items-center gap-2 font-medium">
                          {u.user.name}
                          {self && <span className="text-muted-foreground">(you)</span>}
                          {u.user.disabled && <Badge variant="destructive">Disabled</Badge>}
                          {u.user.twoFactorEnabled && (
                            <Badge variant="outline" title="Logs in with a code from an authenticator app">
                              2FA
                            </Badge>
                          )}
                        </div>
                        <div className="text-xs text-muted-foreground">{u.user.email}</div>
                      </TableCell>
                      <TableCell>
                        <SimpleSelect
                          size="sm"
                          className="w-28"
                          options={roleOptions}
                          value={u.user.role}
                          disabled={self}
                          onChange={(role) =>
                            update(u, { role: role as SiteRole }, `${u.user.name} is now ${role}`)
                          }
                        />
                      </TableCell>
                      <TableCell>
                        <div className="flex max-w-80 flex-wrap gap-1">
                          {u.groups.length === 0 && <span className="text-xs text-muted-foreground">none</span>}
                          {u.groups.map((m) => (
                            <Link key={m.groupId} href={`/groups/${m.groupId}`}>
                              <Badge variant={m.blocked ? "destructive" : "secondary"}>
                                {m.groupName} · {m.blocked ? "blocked" : roleLabel[m.role]}
                              </Badge>
                            </Link>
                          ))}
                        </div>
                      </TableCell>
                      <TableCell
                        className="hidden text-muted-foreground lg:table-cell"
                        title={formatDateTime(u.user.lastLoginAt)}
                      >
                        {u.user.lastLoginAt ? formatRelative(u.user.lastLoginAt) : "never"}
                      </TableCell>
                      <TableCell className="pr-4">
                        <div className="flex justify-end gap-1">
                          {u.user.disabled ? (
                            <Button size="sm" variant="outline" onClick={() => update(u, { disabled: false }, `${u.user.name} enabled`)}>
                              <CheckIcon /> Enable
                            </Button>
                          ) : (
                            <Button size="sm" variant="ghost" disabled={self} onClick={() => update(u, { disabled: true }, `${u.user.name} disabled`)}>
                              <BanIcon /> Disable
                            </Button>
                          )}
                          {u.user.twoFactorEnabled && (
                            <Button size="sm" variant="ghost" onClick={() => setResetting(u)} title="Turn off their two-factor login (lost phone)">
                              <ShieldOffIcon /> Reset 2FA
                            </Button>
                          )}
                          <Button size="sm" variant="ghost" className="text-destructive" disabled={self} onClick={() => setDeleting(u)}>
                            <Trash2Icon /> Delete
                          </Button>
                        </div>
                      </TableCell>
                    </TableRow>
                  )
                })}
                {data && rows.length === 0 && (
                  <TableRow>
                    <TableCell colSpan={5} className="py-8 text-center text-muted-foreground">
                      <UsersIcon className="mx-auto mb-2 size-5" /> No user matches.
                    </TableCell>
                  </TableRow>
                )}
              </TableBody>
            </Table>
          </CardContent>
        </Card>
      )}
      <AlertDialog open={resetting !== null} onOpenChange={(o) => !o && setResetting(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Reset the two-factor login of {resetting?.user.email}?</AlertDialogTitle>
            <AlertDialogDescription>
              For someone who lost their phone and their recovery codes. They will log in with their
              password alone, and can turn two-factor on again from their Account page. Make sure
              the request really comes from them.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              onClick={async () => {
                const u = resetting
                setResetting(null)
                if (!u) return
                try {
                  await adminApi.resetTwoFactor(u.user.id)
                  toast.success(`Two-factor login of ${u.user.email} turned off`)
                  reload()
                } catch (err) {
                  toastError("Reset 2FA", err)
                }
              }}
            >
              Reset
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
      <AlertDialog open={deleting !== null} onOpenChange={(o) => !o && setDeleting(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete {deleting?.user.email}?</AlertDialogTitle>
            <AlertDialogDescription>
              The account and its group memberships are removed. Someone who owns a group can&apos;t
              be deleted: give the ownership away or delete the group first. This can&apos;t be undone.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              onClick={async () => {
                const u = deleting
                setDeleting(null)
                if (!u) return
                try {
                  await adminApi.deleteUser(u.user.id)
                  toast.success(`${u.user.email} deleted`)
                  reload()
                } catch (err) {
                  toastError("Delete user", err)
                }
              }}
            >
              Delete
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  )
}
