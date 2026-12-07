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
import { SimpleSelect } from "@/components/simple-select"
import { api, type CreateContainerRequest, type Group } from "@/lib/api"
import { toastError } from "@/lib/toast"

/** Empty fields are left out, so the engine's defaults (lowered to the group's quota) apply. */
function readForm(form: HTMLFormElement, groupId: number): CreateContainerRequest {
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
    groupId,
    hostname: text("hostname"),
    memory: text("memory"),
    cpuPercent: num("cpuPercent"),
    maxPids: num("maxPids"),
    ip: text("ip"),
  }
}

/**
 * New container in `group`, or, with `choices` (a site admin looking at every
 * group), in the group picked in the form.
 */
export function CreateContainerDialog({
  onCreated,
  group,
  choices = [],
  disabled,
}: {
  onCreated: () => void
  group?: Group | null
  choices?: Group[]
  disabled?: boolean
}) {
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)
  const [picked, setPicked] = useState<string>("")
  const target = group ?? choices.find((g) => String(g.id) === picked) ?? null

  async function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    if (!target) return
    setBusy(true)
    try {
      const c = await api.create(readForm(e.currentTarget, target.id))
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
      <DialogTrigger render={<Button disabled={disabled} />}>
        <PlusIcon /> New container
      </DialogTrigger>
      <DialogContent>
        <form onSubmit={submit} className="grid gap-4">
          <DialogHeader>
            <DialogTitle>New container</DialogTitle>
            <DialogDescription>
              Every field is optional. Empty fields use the engine defaults, lowered to the
              group&apos;s quota. The container is created stopped; start it from the list.
            </DialogDescription>
          </DialogHeader>
          {!group && (
            <div className="grid gap-1.5">
              <Label>Group</Label>
              <SimpleSelect
                className="w-full"
                value={picked}
                onChange={setPicked}
                options={choices.map((g) => ({ value: String(g.id), label: g.name }))}
              />
            </div>
          )}
          {target && (
            <p className="text-xs text-muted-foreground">
              Quota of {target.name}: {target.containerCount}/{target.maxContainers} containers, at
              most {target.maxMemory} memory, {target.maxCpuPercent}% CPU and {target.maxPids}{" "}
              processes per container.
            </p>
          )}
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
            <Button type="submit" disabled={busy || !target}>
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
