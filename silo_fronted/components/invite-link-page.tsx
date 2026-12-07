"use client"

import { useEffect, useState } from "react"
import Link from "next/link"
import { useParams, useRouter } from "next/navigation"
import { toast } from "sonner"

import { ErrorCard } from "@/components/container-list"
import { InviteCard } from "@/components/notifications-page"
import { useSession } from "@/components/session-provider"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { Skeleton } from "@/components/ui/skeleton"
import { invitesApi, type Invite } from "@/lib/api"
import { toastError } from "@/lib/toast"

/** The page an invitation email links to (/invites/<token>). */
export function InviteLinkPage() {
  const { token } = useParams<{ token: string }>()
  const session = useSession()
  const router = useRouter()
  const [invite, setInvite] = useState<Invite>()
  const [error, setError] = useState<unknown>()
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    invitesApi.byToken(token).then(setInvite, setError)
  }, [token])

  async function respond(accept: boolean) {
    if (!invite) return
    setBusy(true)
    try {
      const r = accept ? await invitesApi.acceptToken(token) : await invitesApi.declineToken(token)
      setInvite(r)
      await session.reload()
      if (accept) {
        toast.success(`You joined ${r.groupName}`)
        session.setScope(r.groupId)
        router.push("/")
      } else {
        toast.success("Invitation declined")
      }
    } catch (err) {
      toastError(accept ? "Accept" : "Decline", err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="mx-auto grid max-w-md gap-4">
      <h1 className="font-heading text-2xl font-semibold tracking-tight">Invitation</h1>
      {error ? (
        <>
          <ErrorCard error={error} />
          <p className="text-sm text-muted-foreground">
            Logged in as {session.user.email}.{" "}
            <button className="underline" onClick={() => session.logout()}>
              Log in with another account
            </button>
          </p>
        </>
      ) : !invite ? (
        <Skeleton className="h-40 w-full" />
      ) : invite.status === "pending" ? (
        <InviteCard invite={invite} busy={busy} onRespond={respond} />
      ) : (
        <Card>
          <CardContent className="grid gap-3 py-6 text-center text-sm">
            <p>
              This invitation to <strong>{invite.groupName}</strong> is {invite.status}.
            </p>
            <Button size="sm" variant="outline" className="mx-auto" nativeButton={false} render={<Link href="/groups" />}>
              Go to my groups
            </Button>
          </CardContent>
        </Card>
      )}
    </div>
  )
}
