"use client"

import Link from "next/link"
import { useRouter } from "next/navigation"
import { BellIcon, ContainerIcon, SettingsIcon, UsersIcon } from "lucide-react"

import { CreateGroupDialog } from "@/components/groups/create-group-dialog"
import { GroupStatusBadge } from "@/components/groups/group-status-badge"
import { useSession } from "@/components/session-provider"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardDescription, CardFooter, CardHeader, CardTitle } from "@/components/ui/card"
import { roleLabel, type Group } from "@/lib/api"

/** The user's groups: switch to one, manage it, or create a new one. */
export function GroupsPage() {
  const session = useSession()
  const router = useRouter()
  const mine = session.groups.filter((g) => g.myRole && g.myRole !== "admin")

  function open(g: Group) {
    session.setScope(g.id)
    router.push("/")
  }

  return (
    <div className="grid gap-6">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="font-heading flex items-center gap-2 text-2xl font-semibold tracking-tight">
            <UsersIcon className="size-6" /> Groups
          </h1>
          <p className="text-sm text-muted-foreground">
            Each group has its own containers, monitor and logs. Only its members see them.
          </p>
        </div>
        <CreateGroupDialog
          onCreated={async (g) => {
            await session.reload()
            session.setScope(g.id)
          }}
        />
      </div>

      {session.invites.length > 0 && (
        <Card>
          <CardContent className="flex flex-wrap items-center justify-between gap-3 text-sm">
            <span className="flex items-center gap-2">
              <BellIcon className="size-4" />
              You have {session.invites.length} pending invitation{session.invites.length > 1 && "s"}.
            </span>
            <Button size="sm" variant="outline" nativeButton={false} render={<Link href="/notifications" />}>
              See invitations
            </Button>
          </CardContent>
        </Card>
      )}

      {mine.length === 0 ? (
        <Card>
          <CardContent className="py-12 text-center text-sm text-muted-foreground">
            You aren&apos;t in any group yet. Create one, or ask a group&apos;s owner to invite you.
            {session.isAdmin && (
              <>
                {" "}
                As an administrator you can also open every group from{" "}
                <Link href="/admin/groups" className="underline">
                  Admin · Groups
                </Link>
                .
              </>
            )}
          </CardContent>
        </Card>
      ) : (
        <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
          {mine.map((g) => (
            <Card key={g.id} className={session.scope === g.id ? "ring-2 ring-primary/40" : undefined}>
              <CardHeader>
                <CardTitle className="flex items-start justify-between gap-2">
                  <span className="truncate">{g.name}</span>
                  <GroupStatusBadge status={g.status} short />
                </CardTitle>
                <CardDescription className="line-clamp-2 min-h-10">
                  {g.description || "No description."}
                </CardDescription>
              </CardHeader>
              <CardContent className="grid gap-1 text-sm">
                <div className="flex items-center gap-2">
                  <Badge variant="secondary">{roleLabel[g.myRole] ?? g.myRole}</Badge>
                  {g.ownerName && g.myRole !== "owner" && (
                    <span className="text-muted-foreground">owner: {g.ownerName}</span>
                  )}
                </div>
                <div className="text-muted-foreground">
                  {g.containerCount} / {g.maxContainers} containers · {g.memberCount} member
                  {g.memberCount !== 1 && "s"}
                </div>
                <div className="text-xs text-muted-foreground">
                  Per container: {g.maxMemory} memory, {g.maxCpuPercent}% CPU, {g.maxPids} processes
                </div>
              </CardContent>
              <CardFooter className="gap-2">
                <Button size="sm" onClick={() => open(g)}>
                  <ContainerIcon /> Open
                </Button>
                <Button size="sm" variant="outline" nativeButton={false} render={<Link href={`/groups/${g.id}`} />}>
                  <SettingsIcon /> {g.permissions.includes("manageMembers") ? "Manage" : "Details"}
                </Button>
              </CardFooter>
            </Card>
          ))}
        </div>
      )}
    </div>
  )
}
