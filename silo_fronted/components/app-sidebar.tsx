"use client"

import { Suspense } from "react"
import Link from "next/link"
import { usePathname } from "next/navigation"
import { ActivityIcon, BoxesIcon, ContainerIcon, ScrollTextIcon } from "lucide-react"

import { ApiStatus } from "@/components/api-status"
import {
  Sidebar,
  SidebarContent,
  SidebarFooter,
  SidebarGroup,
  SidebarGroupContent,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuBadge,
  SidebarMenuButton,
  SidebarMenuItem,
  SidebarMenuSub,
  SidebarMenuSubButton,
  SidebarMenuSubItem,
  SidebarRail,
} from "@/components/ui/sidebar"
import { usePoll } from "@/hooks/use-poll"
import { api } from "@/lib/api"
import { cn } from "@/lib/utils"

const statusDot = {
  running: "bg-emerald-500",
  stopped: "bg-zinc-400",
  created: "bg-sky-500",
}

/** The app's navigation. Collapses to icons (Ctrl/Cmd+B or the button in the top bar). */
export function AppSidebar() {
  return (
    <Sidebar collapsible="icon">
      <SidebarHeader>
        <SidebarMenu>
          <SidebarMenuItem>
            <SidebarMenuButton size="lg" render={<Link href="/" />} tooltip="Silo">
              <div className="flex aspect-square size-8 items-center justify-center rounded-lg bg-primary text-primary-foreground">
                <BoxesIcon className="size-4" />
              </div>
              <div className="grid flex-1 text-left leading-tight">
                <span className="font-semibold">Silo</span>
                <span className="text-xs text-muted-foreground">container engine</span>
              </div>
            </SidebarMenuButton>
          </SidebarMenuItem>
        </SidebarMenu>
      </SidebarHeader>

      <SidebarContent>
        {/* usePathname needs a Suspense boundary with cacheComponents; the
            fallback is the same menu with nothing highlighted. */}
        <Suspense fallback={<Nav pathname="" />}>
          <CurrentNav />
        </Suspense>
      </SidebarContent>

      <SidebarFooter>
        <ApiStatus />
      </SidebarFooter>
      <SidebarRail />
    </Sidebar>
  )
}

function CurrentNav() {
  return <Nav pathname={usePathname()} />
}

function Nav({ pathname }: { pathname: string }) {
  const { data: containers } = usePoll(api.list, 5000)
  const running = containers?.filter((c) => c.status === "running").length ?? 0
  return (
    <SidebarGroup>
      <SidebarGroupLabel>Navigation</SidebarGroupLabel>
      <SidebarGroupContent>
        <SidebarMenu>
          <SidebarMenuItem>
            <SidebarMenuButton
              render={<Link href="/" />}
              isActive={pathname === "/" || pathname.startsWith("/containers")}
              tooltip="Containers"
            >
              <ContainerIcon />
              <span>Containers</span>
            </SidebarMenuButton>
            {containers && containers.length > 0 && (
              <SidebarMenuBadge>
                {running}/{containers.length}
              </SidebarMenuBadge>
            )}
            {containers && containers.length > 0 && (
              <SidebarMenuSub>
                {containers.map((c) => (
                  <SidebarMenuSubItem key={c.id}>
                    <SidebarMenuSubButton
                      render={<Link href={`/containers/${c.id}`} />}
                      isActive={pathname === `/containers/${c.id}`}
                    >
                      <span className={cn("size-1.5 shrink-0 rounded-full", statusDot[c.status])} />
                      <span>{c.hostname}</span>
                    </SidebarMenuSubButton>
                  </SidebarMenuSubItem>
                ))}
              </SidebarMenuSub>
            )}
          </SidebarMenuItem>
          <SidebarMenuItem>
            <SidebarMenuButton
              render={<Link href="/monitor" />}
              isActive={pathname.startsWith("/monitor")}
              tooltip="Monitor"
            >
              <ActivityIcon />
              <span>Monitor</span>
            </SidebarMenuButton>
          </SidebarMenuItem>
          <SidebarMenuItem>
            <SidebarMenuButton
              render={<Link href="/logs" />}
              isActive={pathname.startsWith("/logs")}
              tooltip="Logs"
            >
              <ScrollTextIcon />
              <span>Logs</span>
            </SidebarMenuButton>
          </SidebarMenuItem>
        </SidebarMenu>
      </SidebarGroupContent>
    </SidebarGroup>
  )
}
