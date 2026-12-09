"use client"

import Link from "next/link"
import { usePathname, useRouter } from "next/navigation"
import {
  ActivityIcon,
  BellIcon,
  BotIcon,
  BoxesIcon,
  CheckIcon,
  ChevronsUpDownIcon,
  ContainerIcon,
  LayersIcon,
  LogOutIcon,
  PlusIcon,
  ScrollTextIcon,
  ShieldIcon,
  UserIcon,
  UsersIcon,
} from "lucide-react"

import { ApiStatus } from "@/components/api-status"
import { useSession } from "@/components/session-provider"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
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
import { api, roleLabel } from "@/lib/api"
import { cn } from "@/lib/utils"

const statusDot = {
  running: "bg-emerald-500",
  stopped: "bg-zinc-400",
  created: "bg-sky-500",
}

/**
 * The app's navigation: the group switcher on top, the pages of the current
 * group, the account pages, the admin pages, and the user's menu. Collapses
 * to icons (Ctrl/Cmd+B or the button in the top bar).
 */
export function AppSidebar() {
  const pathname = usePathname()
  return (
    <Sidebar collapsible="icon">
      <SidebarHeader>
        <GroupSwitcher />
      </SidebarHeader>

      <SidebarContent>
        <GroupNav pathname={pathname} />
        <AccountNav pathname={pathname} />
        <AdminNav pathname={pathname} />
      </SidebarContent>

      <SidebarFooter>
        <ApiStatus />
        <UserMenu />
      </SidebarFooter>
      <SidebarRail />
    </Sidebar>
  )
}

function GroupSwitcher() {
  const session = useSession()
  const router = useRouter()
  const { group, scope, isAdmin } = session
  const mine = session.groups.filter((g) => g.myRole && g.myRole !== "admin")
  const others = session.groups.filter((g) => g.myRole === "admin")
  const title = scope === "all" ? "All groups" : (group?.name ?? "No group")
  const subtitle =
    scope === "all"
      ? "site administrator"
      : group
        ? `${roleLabel[group.myRole] ?? ""}${group.status !== "active" ? ` · ${group.status}` : ""}`
        : "create or join one"

  function pick(s: number | "all") {
    session.setScope(s)
    router.push("/")
  }

  return (
    <SidebarMenu>
      <SidebarMenuItem>
        <DropdownMenu>
          <DropdownMenuTrigger render={<SidebarMenuButton size="lg" tooltip={title} />}>
            <div className="flex aspect-square size-8 items-center justify-center rounded-lg bg-primary text-primary-foreground">
              <BoxesIcon className="size-4" />
            </div>
            <div className="grid flex-1 text-left leading-tight">
              <span className="truncate font-semibold">{title}</span>
              <span className="truncate text-xs text-muted-foreground">{subtitle}</span>
            </div>
            <ChevronsUpDownIcon className="ml-auto size-4 text-muted-foreground" />
          </DropdownMenuTrigger>
          <DropdownMenuContent className="min-w-60" align="start">
            {mine.length > 0 && (
              <DropdownMenuGroup>
                <DropdownMenuLabel>My groups</DropdownMenuLabel>
                {mine.map((g) => (
                  <DropdownMenuItem key={g.id} onClick={() => pick(g.id)}>
                    <span className="flex-1 truncate">{g.name}</span>
                    {g.status !== "active" && <span className="text-xs text-muted-foreground">{g.status}</span>}
                    {scope === g.id && <CheckIcon />}
                  </DropdownMenuItem>
                ))}
              </DropdownMenuGroup>
            )}
            {isAdmin && (
              <>
                {mine.length > 0 && <DropdownMenuSeparator />}
                <DropdownMenuGroup>
                  <DropdownMenuLabel>Administration</DropdownMenuLabel>
                  <DropdownMenuItem onClick={() => pick("all")}>
                    <LayersIcon />
                    <span className="flex-1">All groups</span>
                    {scope === "all" && <CheckIcon />}
                  </DropdownMenuItem>
                  {others.map((g) => (
                    <DropdownMenuItem key={g.id} onClick={() => pick(g.id)}>
                      <span className="flex-1 truncate">{g.name}</span>
                      {g.status !== "active" && <span className="text-xs text-muted-foreground">{g.status}</span>}
                      {scope === g.id && <CheckIcon />}
                    </DropdownMenuItem>
                  ))}
                </DropdownMenuGroup>
              </>
            )}
            <DropdownMenuSeparator />
            <DropdownMenuItem onClick={() => router.push("/groups")}>
              <PlusIcon /> Create or manage groups
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      </SidebarMenuItem>
    </SidebarMenu>
  )
}

function GroupNav({ pathname }: { pathname: string }) {
  const { scope, groupId } = useSession()
  const { data: containers } = usePoll(() => (scope === null ? Promise.resolve([]) : api.list(groupId)), 5000)
  const running = containers?.filter((c) => c.status === "running").length ?? 0
  return (
    <SidebarGroup>
      <SidebarGroupLabel>{scope === "all" ? "All groups" : "Group"}</SidebarGroupLabel>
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
          <NavItem href="/monitor" icon={<ActivityIcon />} label="Monitor" active={pathname.startsWith("/monitor")} />
          <NavItem href="/logs" icon={<ScrollTextIcon />} label="Logs" active={pathname.startsWith("/logs")} />
          <NavItem href="/assistant" icon={<BotIcon />} label="Assistant" active={pathname.startsWith("/assistant")} />
        </SidebarMenu>
      </SidebarGroupContent>
    </SidebarGroup>
  )
}

function AccountNav({ pathname }: { pathname: string }) {
  const { invites } = useSession()
  return (
    <SidebarGroup>
      <SidebarGroupLabel>You</SidebarGroupLabel>
      <SidebarGroupContent>
        <SidebarMenu>
          <NavItem href="/groups" icon={<UsersIcon />} label="Groups" active={pathname.startsWith("/groups")} />
          <NavItem
            href="/notifications"
            icon={<BellIcon />}
            label="Notifications"
            active={pathname.startsWith("/notifications") || pathname.startsWith("/invites")}
            badge={invites.length || undefined}
          />
        </SidebarMenu>
      </SidebarGroupContent>
    </SidebarGroup>
  )
}

function AdminNav({ pathname }: { pathname: string }) {
  const { isAdmin, groups } = useSession()
  if (!isAdmin) return null
  const pending = groups.filter((g) => g.status === "pending").length
  return (
    <SidebarGroup>
      <SidebarGroupLabel>Administration</SidebarGroupLabel>
      <SidebarGroupContent>
        <SidebarMenu>
          <NavItem href="/admin/users" icon={<ShieldIcon />} label="Users" active={pathname.startsWith("/admin/users")} />
          <NavItem
            href="/admin/groups"
            icon={<LayersIcon />}
            label="All groups"
            active={pathname.startsWith("/admin/groups")}
            badge={pending || undefined}
          />
        </SidebarMenu>
      </SidebarGroupContent>
    </SidebarGroup>
  )
}

function NavItem({
  href,
  icon,
  label,
  active,
  badge,
}: {
  href: string
  icon: React.ReactNode
  label: string
  active: boolean
  badge?: number
}) {
  return (
    <SidebarMenuItem>
      <SidebarMenuButton render={<Link href={href} />} isActive={active} tooltip={label}>
        {icon}
        <span>{label}</span>
      </SidebarMenuButton>
      {badge !== undefined && <SidebarMenuBadge>{badge}</SidebarMenuBadge>}
    </SidebarMenuItem>
  )
}

function UserMenu() {
  const { user, logout } = useSession()
  const router = useRouter()
  return (
    <SidebarMenu>
      <SidebarMenuItem>
        <DropdownMenu>
          <DropdownMenuTrigger render={<SidebarMenuButton size="lg" tooltip={user.email} />}>
            <span className="flex size-8 shrink-0 items-center justify-center rounded-lg bg-muted text-sm font-semibold uppercase">
              {user.name.slice(0, 1)}
            </span>
            <div className="grid flex-1 text-left leading-tight">
              <span className="truncate text-sm">{user.name}</span>
              <span className="truncate text-xs text-muted-foreground">{user.email}</span>
            </div>
            <ChevronsUpDownIcon className="ml-auto size-4 text-muted-foreground" />
          </DropdownMenuTrigger>
          <DropdownMenuContent className="min-w-56" side="top" align="start">
            <DropdownMenuItem onClick={() => router.push("/account")}>
              <UserIcon /> Account
            </DropdownMenuItem>
            <DropdownMenuSeparator />
            <DropdownMenuItem onClick={() => logout()}>
              <LogOutIcon /> Log out
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      </SidebarMenuItem>
    </SidebarMenu>
  )
}
