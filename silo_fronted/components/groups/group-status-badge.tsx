import { Badge } from "@/components/ui/badge"
import type { GroupStatus } from "@/lib/api"
import { cn } from "@/lib/utils"

const styles: Record<GroupStatus, { dot: string; label: string }> = {
  pending: { dot: "bg-amber-500", label: "Waiting for approval" },
  active: { dot: "bg-emerald-500", label: "Active" },
  rejected: { dot: "bg-red-500", label: "Rejected" },
  suspended: { dot: "bg-zinc-500", label: "Suspended" },
}

export function GroupStatusBadge({ status, short = false }: { status: GroupStatus; short?: boolean }) {
  const s = styles[status] ?? { dot: "bg-zinc-400", label: status }
  return (
    <Badge variant="outline" className="gap-1.5">
      <span className={cn("size-1.5 rounded-full", s.dot)} />
      {short && status === "pending" ? "Pending" : s.label}
    </Badge>
  )
}
