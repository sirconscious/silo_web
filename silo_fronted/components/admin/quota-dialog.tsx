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
import { adminApi, type Group, type Quota } from "@/lib/api"
import { toastError } from "@/lib/toast"

/** Admin: a group's quota (number of containers, and the highest limits per container). */
export function QuotaDialog({ group, onChanged }: { group: Group; onChanged: () => void }) {
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)

  async function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const f = new FormData(e.currentTarget)
    const quota: Quota = {
      maxContainers: Number(f.get("maxContainers")),
      maxMemory: String(f.get("maxMemory") ?? "").trim(),
      maxCpuPercent: Number(f.get("maxCpuPercent")),
      maxPids: Number(f.get("maxPids")),
    }
    setBusy(true)
    try {
      await adminApi.setQuota(group.id, quota)
      toast.success(`Quota of ${group.name} saved`)
      setOpen(false)
      onChanged()
    } catch (err) {
      toastError("Save quota", err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger render={<Button variant="outline" size="sm" />}>
        <GaugeIcon /> Quota
      </DialogTrigger>
      <DialogContent>
        <form onSubmit={submit} className="grid gap-4">
          <DialogHeader>
            <DialogTitle>Quota of {group.name}</DialogTitle>
            <DialogDescription>
              Checked when a container is created and when its limits change. Containers that
              already exist keep their limits.
            </DialogDescription>
          </DialogHeader>
          <div className="grid grid-cols-2 gap-3">
            <Field name="maxContainers" label="Containers" type="number" min={0} max={253} defaultValue={group.maxContainers} required />
            <Field name="maxMemory" label="Memory per container" defaultValue={group.maxMemory} placeholder="256M, 1G, max" required />
            <Field name="maxCpuPercent" label="CPU % per container" type="number" min={1} max={100} defaultValue={group.maxCpuPercent} required />
            <Field name="maxPids" label="Processes per container" type="number" min={1} defaultValue={group.maxPids} required />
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
