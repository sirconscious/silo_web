"use client"

import { useState } from "react"
import { BellIcon, CheckIcon, XIcon } from "lucide-react"
import { toast } from "sonner"

import { useSession } from "@/components/session-provider"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardDescription, CardFooter, CardHeader, CardTitle } from "@/components/ui/card"
import { invitesApi, roleLabel, type Invite } from "@/lib/api"
import { formatDateTime, formatRelative } from "@/lib/format"
import { toastError } from "@/lib/toast"

/** The user's pending invitations, to accept or decline. */
export function NotificationsPage() {
  const session = useSession()
  const [busy, setBusy] = useState<number | null>(null)

  async function respond(invite: Invite, accept: boolean) {
    setBusy(invite.id)
    try {
      if (accept) {
        await invitesApi.accept(invite.id)
        toast.success(`You joined ${invite.groupName}`)
        await session.reload()
        session.setScope(invite.groupId)
      } else {
        await invitesApi.decline(invite.id)
        toast.success(`Invitation to ${invite.groupName} declined`)
        await session.reload()
      }
    } catch (err) {
      toastError(accept ? "Accept" : "Decline", err)
      await session.reload()
    } finally {
      setBusy(null)
    }
  }

  return (
    <div className="grid gap-6">
      <div>
        <h1 className="font-heading flex items-center gap-2 text-2xl font-semibold tracking-tight">
          <BellIcon className="size-6" /> Notifications
        </h1>
        <p className="text-sm text-muted-foreground">
          Invitations to groups sent to {session.user.email}.
        </p>
      </div>
      {session.invites.length === 0 ? (
        <Card>
          <CardContent className="py-12 text-center text-sm text-muted-foreground">
            No pending invitations.
          </CardContent>
        </Card>
      ) : (
        <div className="grid gap-4 sm:grid-cols-2">
          {session.invites.map((i) => (
            <InviteCard key={i.id} invite={i} busy={busy === i.id} onRespond={(a) => respond(i, a)} />
          ))}
        </div>
      )}
    </div>
  )
}

export function InviteCard({
  invite,
  busy,
  onRespond,
}: {
  invite: Invite
  busy: boolean
  onRespond: (accept: boolean) => void
}) {
  return (
    <Card>
      <CardHeader>
        <CardTitle>{invite.groupName}</CardTitle>
        <CardDescription>
          {invite.invitedByName ?? "Someone"} invited you as{" "}
          <span className="font-medium text-foreground">{roleLabel[invite.role]}</span>{" "}
          {formatRelative(invite.createdAt)}.
        </CardDescription>
      </CardHeader>
      <CardContent className="text-xs text-muted-foreground">
        {invite.role === "supervisor"
          ? "Supervisors can see the containers, the monitor and the logs, but can't change anything."
          : "Co-owners can create, start, stop and delete containers, open shells and install packages."}{" "}
        Expires {formatDateTime(invite.expiresAt)}.
      </CardContent>
      <CardFooter className="gap-2">
        <Button size="sm" disabled={busy} onClick={() => onRespond(true)}>
          <CheckIcon /> Accept
        </Button>
        <Button size="sm" variant="outline" disabled={busy} onClick={() => onRespond(false)}>
          <XIcon /> Decline
        </Button>
      </CardFooter>
    </Card>
  )
}
