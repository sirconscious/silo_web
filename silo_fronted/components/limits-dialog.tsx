"use client"

import { useState } from "react"
import { GaugeIcon } from "lucide-react"
import { toast } from "sonner"

import { Field } from "@/components/create-container-dialog"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui/dialog"
import { api, type Container, type UpdateLimitsRequest } from "@/lib/api"
import { toastError } from "@/lib/toast"

export function LimitsDialog({
  container,
  onChanged,
  size = "sm",
}: {
  container: Container
  onChanged: () => void
  size?: "sm" | "default"
}) {
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)

  async function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const f = new FormData(e.currentTarget)
    const memory = String(f.get("memory")).trim()
    const cpu = Number(f.get("cpuPercent"))
    const pids = Number(f.get("maxPids"))

    // Send only what changed.
    const body: UpdateLimitsRequest = {}
    if (memory !== container.memory) body.memory = memory
    if (cpu !== container.cpuPercent) body.cpuPercent = cpu
    if (pids !== container.maxPids) body.maxPids = pids
    if (Object.keys(body).length === 0) {
      setOpen(false)
      return
    }

    setBusy(true)
    try {
      await api.updateLimits(container.id, body)
      toast.success(`Limits updated for ${container.hostname}`, {
        description: container.status === "running" ? "Applied live." : "Applied on next start.",
      })
      setOpen(false)
      onChanged()
    } catch (err) {
      toastError("Update limits", err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger render={<Button variant="outline" size={size} />}>
        <GaugeIcon /> Limits
      </DialogTrigger>
      <DialogContent>
        {/* key: reset the fields to the current values each time it opens */}
        <form key={String(open)} onSubmit={submit} className="grid gap-4">
          <DialogHeader>
            <DialogTitle>Limits for {container.hostname}</DialogTitle>
            <DialogDescription>
              {container.status === "running"
                ? "The container is running: changes apply right away."
                : "Changes are saved and apply when the container starts."}
            </DialogDescription>
          </DialogHeader>
          <div className="grid grid-cols-3 gap-3">
            <Field name="memory" label="Memory" defaultValue={container.memory} required />
            <Field
              name="cpuPercent"
              label="CPU %"
              type="number"
              min={1}
              max={100}
              defaultValue={container.cpuPercent}
              required
            />
            <Field
              name="maxPids"
              label="Max processes"
              type="number"
              min={1}
              defaultValue={container.maxPids}
              required
            />
          </div>
          <DialogFooter>
            <Button type="submit" disabled={busy}>
              {busy ? "Saving…" : "Save"}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
