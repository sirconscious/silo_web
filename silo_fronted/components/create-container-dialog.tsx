"use client"

import { useState } from "react"
import { PlusIcon } from "lucide-react"
import { toast } from "sonner"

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
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { api, type CreateContainerRequest } from "@/lib/api"
import { toastError } from "@/lib/toast"

/** Empty fields are left out, so the engine's defaults apply. */
function readForm(form: HTMLFormElement): CreateContainerRequest {
  const f = new FormData(form)
  const text = (name: string) => {
    const v = String(f.get(name) ?? "").trim()
    return v === "" ? undefined : v
  }
  const num = (name: string) => {
    const v = text(name)
    return v === undefined ? undefined : Number(v)
  }
  return {
    hostname: text("hostname"),
    memory: text("memory"),
    cpuPercent: num("cpuPercent"),
    maxPids: num("maxPids"),
    ip: text("ip"),
  }
}

export function CreateContainerDialog({ onCreated }: { onCreated: () => void }) {
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)

  async function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    setBusy(true)
    try {
      const c = await api.create(readForm(e.currentTarget))
      toast.success(`Created ${c.hostname}`, { description: `${c.id} · ${c.ip}` })
      setOpen(false)
      onCreated()
    } catch (err) {
      toastError("Create", err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger render={<Button />}>
        <PlusIcon /> New container
      </DialogTrigger>
      <DialogContent>
        <form onSubmit={submit} className="grid gap-4">
          <DialogHeader>
            <DialogTitle>New container</DialogTitle>
            <DialogDescription>
              Every field is optional. Empty fields use the engine defaults. The container is
              created stopped; start it from the list.
            </DialogDescription>
          </DialogHeader>
          <div className="grid grid-cols-2 gap-3">
            <Field name="hostname" label="Hostname" placeholder="silo" className="col-span-2" />
            <Field name="memory" label="Memory" placeholder="100M" />
            <Field
              name="cpuPercent"
              label="CPU %"
              placeholder="50"
              type="number"
              min={1}
              max={100}
            />
            <Field name="maxPids" label="Max processes" placeholder="20" type="number" min={1} />
            <Field name="ip" label="IP" placeholder="auto (10.0.0.x)" />
          </div>
          <DialogFooter>
            <Button type="submit" disabled={busy}>
              {busy ? "Creating…" : "Create"}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

export function Field({
  label,
  name,
  className,
  ...props
}: React.ComponentProps<"input"> & { label: string; name: string }) {
  return (
    <div className={`grid gap-1.5 ${className ?? ""}`}>
      <Label htmlFor={name}>{label}</Label>
      <Input id={name} name={name} {...props} />
    </div>
  )
}
