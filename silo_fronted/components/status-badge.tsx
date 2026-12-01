import { Badge } from "@/components/ui/badge"
import { cn } from "@/lib/utils"
import type { ContainerStatus } from "@/lib/api"

const styles: Record<ContainerStatus, { dot: string; label: string }> = {
  running: { dot: "bg-emerald-500", label: "Running" },
  stopped: { dot: "bg-zinc-400", label: "Stopped" },
  created: { dot: "bg-sky-500", label: "Created" },
}

export function StatusBadge({ status }: { status: ContainerStatus }) {
  const s = styles[status] ?? { dot: "bg-zinc-400", label: status }
  return (
    <Badge variant="outline" className="gap-1.5">
      <span
        className={cn("size-1.5 rounded-full", s.dot, status === "running" && "animate-pulse")}
      />
      {s.label}
    </Badge>
  )
}
