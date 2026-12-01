"use client"

import { usePoll } from "@/hooks/use-poll"
import { api } from "@/lib/api"
import { cn } from "@/lib/utils"

/** Small dot in the header: is the API up, and is it running as root? */
export function ApiStatus() {
  const { data, error, loading } = usePoll(api.health, 10000)

  let dot = "bg-zinc-400"
  let text = "Checking API…"
  if (!loading && error) {
    dot = "bg-red-500"
    text = "API unreachable"
  } else if (data && !data.root) {
    dot = "bg-amber-500"
    text = "API not root: start/stop/delete disabled"
  } else if (data) {
    dot = "bg-emerald-500"
    text = "API online"
  }

  return (
    <div className="flex items-center gap-2 text-xs text-muted-foreground">
      <span className={cn("size-2 rounded-full", dot)} />
      {text}
    </div>
  )
}
