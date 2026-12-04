"use client"

import { SidebarMenu, SidebarMenuButton, SidebarMenuItem } from "@/components/ui/sidebar"
import { usePoll } from "@/hooks/use-poll"
import { api } from "@/lib/api"
import { cn } from "@/lib/utils"

/** Sidebar footer: is the API up, and is it running as root? Checked every 10 s. */
export function ApiStatus() {
  const { data, error, loading } = usePoll(api.health, 10000)

  let dot = "bg-zinc-400"
  let text = "Checking API…"
  let hint = ""
  if (!loading && error) {
    dot = "bg-red-500"
    text = "API unreachable"
    hint = "Start Silo.Api"
  } else if (data && !data.root) {
    dot = "bg-amber-500"
    text = "API not root"
    hint = "Start, stop, delete and shell need sudo"
  } else if (data) {
    dot = "bg-emerald-500"
    text = "API online"
    hint = "running as root"
  }

  return (
    <SidebarMenu>
      <SidebarMenuItem>
        <SidebarMenuButton
          size="lg"
          tooltip={hint ? `${text}: ${hint}` : text}
          className="cursor-default hover:bg-transparent active:bg-transparent"
        >
          <span className="flex size-8 shrink-0 items-center justify-center">
            <span className={cn("size-2.5 rounded-full", dot)} />
          </span>
          <div className="grid flex-1 text-left leading-tight">
            <span className="text-sm">{text}</span>
            {hint && <span className="text-xs text-muted-foreground">{hint}</span>}
          </div>
        </SidebarMenuButton>
      </SidebarMenuItem>
    </SidebarMenu>
  )
}
