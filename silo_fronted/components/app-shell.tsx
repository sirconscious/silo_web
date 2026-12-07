"use client"

import { AppSidebar } from "@/components/app-sidebar"
import { SessionProvider, useSession } from "@/components/session-provider"
import { Separator } from "@/components/ui/separator"
import { SidebarInset, SidebarProvider, SidebarTrigger } from "@/components/ui/sidebar"
import { GroupStatusBadge } from "@/components/groups/group-status-badge"
import { roleLabel } from "@/lib/api"

/** The logged-in app: session, sidebar, top bar. */
export function AppShell({ children, fallback }: { children: React.ReactNode; fallback: React.ReactNode }) {
  return (
    <SessionProvider fallback={fallback}>
      <SidebarProvider>
        <AppSidebar />
        <SidebarInset className="bg-muted">
          <TopBar />
          <ScopedMain>{children}</ScopedMain>
        </SidebarInset>
      </SidebarProvider>
    </SessionProvider>
  )
}

function TopBar() {
  const { group, scope } = useSession()
  return (
    <header className="sticky top-0 z-10 flex h-12 shrink-0 items-center gap-2 border-b bg-background px-4">
      <SidebarTrigger className="-ml-1" />
      <Separator orientation="vertical" className="mr-2 h-4" />
      <span className="text-sm text-muted-foreground">Silo</span>
      {scope === "all" && <span className="text-sm">/ All groups</span>}
      {group && (
        <span className="flex items-center gap-2 text-sm">
          / {group.name}
          {group.status !== "active" && <GroupStatusBadge status={group.status} />}
          {group.myRole && (
            <span className="text-xs text-muted-foreground">({roleLabel[group.myRole]})</span>
          )}
        </span>
      )}
    </header>
  )
}

// Changing group remounts the page, so every list loads the new group's data.
function ScopedMain({ children }: { children: React.ReactNode }) {
  const { scope } = useSession()
  return (
    <main key={String(scope)} className="mx-auto w-full max-w-6xl flex-1 px-4 py-8">
      {children}
    </main>
  )
}
