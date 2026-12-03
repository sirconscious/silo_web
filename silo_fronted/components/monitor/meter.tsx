import { cn } from "@/lib/utils"

/** A thin usage bar: value out of max, colored by how full it is. */
export function Meter({
  value,
  max,
  color,
  className,
}: {
  value: number
  max: number | null
  color: string
  className?: string
}) {
  const pct = max ? Math.min(100, (value / max) * 100) : 0
  const hot = pct >= 90 ? "#ef4444" : pct >= 70 ? "#f59e0b" : color
  return (
    <div className={cn("h-1.5 w-full overflow-hidden rounded-full bg-muted", className)}>
      <div
        className="h-full rounded-full transition-[width] duration-500"
        style={{ width: `${pct}%`, backgroundColor: hot }}
      />
    </div>
  )
}
