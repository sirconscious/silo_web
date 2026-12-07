"use client"

import { useState } from "react"
import { PlayIcon, SquareIcon, Trash2Icon } from "lucide-react"
import { toast } from "sonner"

import { LimitsDialog } from "@/components/limits-dialog"
import { useSession } from "@/components/session-provider"
import { ShellButton } from "@/components/shell-window"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from "@/components/ui/alert-dialog"
import { Button } from "@/components/ui/button"
import { api, type Container } from "@/lib/api"
import { toastError } from "@/lib/toast"

type Action = "start" | "stop" | "delete"

/** Start / Stop, Limits and Delete for one container. */
export function ContainerActions({
  container,
  onChanged,
  onDeleted,
  size = "sm",
}: {
  container: Container
  onChanged: () => void
  onDeleted?: () => void
  size?: "sm" | "default"
}) {
  const { can, groups, isAdmin } = useSession()
  const [busy, setBusy] = useState<Action | null>(null)
  const [confirmOpen, setConfirmOpen] = useState(false)
  const running = container.status === "running"

  async function run(action: Action) {
    setBusy(action)
    try {
      if (action === "start") {
        await api.start(container.id)
        toast.success(`Started ${container.hostname}`)
      } else if (action === "stop") {
        await api.stop(container.id)
        toast.success(`Stopped ${container.hostname}`)
      } else {
        await api.remove(container.id)
        toast.success(`Deleted ${container.hostname}`)
        onDeleted?.()
      }
      onChanged()
    } catch (err) {
      const label = { start: "Start", stop: "Stop", delete: "Delete" }[action]
      toastError(`${label} ${container.hostname}`, err)
    } finally {
      setBusy(null)
    }
  }

  // Supervisors only read; a group that isn't active can't start anything.
  if (!can("operate", container.groupId)) return null
  const group = groups.find((g) => g.id === container.groupId)
  const active = isAdmin && !group ? true : group?.status === "active"
  return (
    <div className="flex items-center gap-2">
      {running ? (
        <Button variant="outline" size={size} disabled={busy !== null} onClick={() => run("stop")}>
          <SquareIcon /> {busy === "stop" ? "Stopping…" : "Stop"}
        </Button>
      ) : (
        <Button
          variant="outline"
          size={size}
          disabled={busy !== null || !active}
          title={active ? undefined : "The group isn't active"}
          onClick={() => run("start")}
        >
          <PlayIcon /> {busy === "start" ? "Starting…" : "Start"}
        </Button>
      )}
      {running && can("shell", container.groupId) && (
        <ShellButton container={container} size={size} onClosed={onChanged} />
      )}
      {active && <LimitsDialog container={container} onChanged={onChanged} size={size} />}
      <AlertDialog open={confirmOpen} onOpenChange={setConfirmOpen}>
        <AlertDialogTrigger
          render={<Button variant="destructive" size={size} disabled={busy !== null} />}
        >
          <Trash2Icon /> {busy === "delete" ? "Deleting…" : "Delete"}
        </AlertDialogTrigger>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete {container.hostname}?</AlertDialogTitle>
            <AlertDialogDescription>
              This stops the container and removes its files, IP ({container.ip}) and event log. It
              can&apos;t be undone.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              onClick={() => {
                setConfirmOpen(false)
                run("delete")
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
