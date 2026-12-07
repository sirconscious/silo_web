"use client"

import { useState } from "react"
import { BanIcon, CheckIcon, PauseIcon, PlayIcon } from "lucide-react"
import { toast } from "sonner"

import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Label } from "@/components/ui/label"
import { Textarea } from "@/components/ui/textarea"
import { adminApi, type Group } from "@/lib/api"
import { toastError } from "@/lib/toast"

type Target = "active" | "rejected" | "suspended"

const verbs: Record<Target, string> = { active: "Approve", rejected: "Reject", suspended: "Suspend" }

/** Admin: approve, reject, suspend or reactivate a group. The owner gets an email. */
export function GroupReviewActions({ group, onChanged }: { group: Group; onChanged: () => void }) {
  const [asking, setAsking] = useState<Target | null>(null)
  const [busy, setBusy] = useState(false)

  async function apply(status: Target, reason?: string) {
    setBusy(true)
    try {
      await adminApi.setStatus(group.id, status, reason)
      toast.success(`${group.name}: ${status === "active" ? "active" : status}`)
      setAsking(null)
      onChanged()
    } catch (err) {
      toastError(verbs[status], err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      {group.status !== "active" && (
        <Button size="sm" disabled={busy} onClick={() => apply("active")}>
          {group.status === "pending" ? <CheckIcon /> : <PlayIcon />}
          {group.status === "pending" ? "Approve" : "Activate"}
        </Button>
      )}
      {group.status === "pending" && (
        <Button size="sm" variant="outline" disabled={busy} onClick={() => setAsking("rejected")}>
          <BanIcon /> Reject
        </Button>
      )}
      {group.status === "active" && (
        <Button size="sm" variant="outline" disabled={busy} onClick={() => setAsking("suspended")}>
          <PauseIcon /> Suspend
        </Button>
      )}
      <Dialog open={asking !== null} onOpenChange={(o) => !o && setAsking(null)}>
        <DialogContent>
          <form
            className="grid gap-4"
            onSubmit={(e) => {
              e.preventDefault()
              if (asking) apply(asking, String(new FormData(e.currentTarget).get("reason") ?? ""))
            }}
          >
            <DialogHeader>
              <DialogTitle>
                {asking && verbs[asking]} {group.name}?
              </DialogTitle>
              <DialogDescription>
                {asking === "suspended"
                  ? "Its running containers are stopped, and nothing can be created or started until you activate it again."
                  : "Its members can't create or start containers."}{" "}
                The owner gets an email with the reason.
              </DialogDescription>
            </DialogHeader>
            <div className="grid gap-1.5">
              <Label htmlFor="reason">Reason (optional)</Label>
              <Textarea id="reason" name="reason" maxLength={500} />
            </div>
            <DialogFooter>
              <Button type="submit" variant="destructive" disabled={busy}>
                {asking && verbs[asking]}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>
    </>
  )
}
