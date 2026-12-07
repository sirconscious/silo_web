"use client"

import Link from "next/link"
import { BellIcon, ClockIcon, UsersIcon } from "lucide-react"

import { useSession } from "@/components/session-provider"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import type { Group } from "@/lib/api"

/** Shown instead of the container pages when the user is in no group yet. */
export function NoGroup() {
  const { invites } = useSession()
  return (
    <Card>
      <CardContent className="grid justify-items-center gap-3 py-12 text-center">
        <UsersIcon className="size-8 text-muted-foreground" />
        <div className="grid gap-1">
          <p className="font-medium">You aren&apos;t in a group yet</p>
          <p className="max-w-md text-sm text-muted-foreground">
            Containers belong to groups. Create your own group (an administrator approves it), or
            accept an invitation from a group&apos;s owner.
          </p>
        </div>
        <div className="flex gap-2">
          <Button nativeButton={false} render={<Link href="/groups" />}>
            <UsersIcon /> Create a group
          </Button>
          <Button variant="outline" nativeButton={false} render={<Link href="/notifications" />}>
            <BellIcon /> Invitations{invites.length > 0 && ` (${invites.length})`}
          </Button>
        </div>
      </CardContent>
    </Card>
  )
}

/** A banner when the current group can't create or start containers. */
export function GroupStatusNotice({ group }: { group: Group | null }) {
  if (!group || group.status === "active") return null
  const text = {
    pending: "This group is waiting for an administrator's approval. Until then, containers can't be created or started.",
    rejected: "An administrator rejected this group, so containers can't be created or started.",
    suspended: "An administrator suspended this group: its containers were stopped and can't be started.",
  }[group.status]
  return (
    <Card className="border-amber-500/40 bg-amber-500/5">
      <CardContent className="flex items-start gap-3 text-sm">
        <ClockIcon className="mt-0.5 size-4 shrink-0 text-amber-600" />
        <div>
          <p>{text}</p>
          {group.statusReason && <p className="text-muted-foreground">Reason: {group.statusReason}</p>}
        </div>
      </CardContent>
    </Card>
  )
}
