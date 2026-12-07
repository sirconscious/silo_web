"use client"

import { createContext, useCallback, useContext, useEffect, useMemo, useState } from "react"
import { usePathname, useRouter } from "next/navigation"

import {
  authApi,
  groupsApi,
  invitesApi,
  UNAUTHORIZED_EVENT,
  type Group,
  type Invite,
  type Permission,
  type User,
} from "@/lib/api"

/** Which containers the pages show: one group, or every group (site admins). */
export type Scope = number | "all"

const SCOPE_KEY = "silo.scope"

interface Session {
  user: User
  isAdmin: boolean
  /** The groups the user is in (every group for a site admin). */
  groups: Group[]
  /** Pending invites to the user (the Notifications badge). */
  invites: Invite[]
  /** null: the user is in no group yet. */
  scope: Scope | null
  /** The current group (null when the scope is "all" or there is none). */
  group: Group | null
  /** For API calls: the current group's id, undefined for "all". */
  groupId: number | undefined
  setScope: (scope: Scope) => void
  /** May the user do this in a group? Site admins may do everything. */
  can: (permission: Permission, groupId?: number) => boolean
  reload: () => Promise<void>
  logout: () => Promise<void>
}

const SessionContext = createContext<Session | null>(null)

export function useSession(): Session {
  const s = useContext(SessionContext)
  if (!s) throw new Error("useSession outside SessionProvider")
  return s
}

function pickScope(groups: Group[], isAdmin: boolean, saved: string | null): Scope | null {
  if (saved === "all" && isAdmin) return "all"
  const savedId = Number(saved)
  if (saved && groups.some((g) => g.id === savedId)) return savedId
  const mine = groups.filter((g) => g.myRole && g.myRole !== "admin")
  const first = mine.find((g) => g.status === "active") ?? mine[0]
  if (first) return first.id
  return isAdmin ? "all" : null
}

/**
 * Loads who is logged in, their groups and invites, and keeps the chosen
 * group (saved in localStorage). Any 401 from the API sends the user to the
 * login page, coming back here afterwards.
 */
export function SessionProvider({ children, fallback }: { children: React.ReactNode; fallback: React.ReactNode }) {
  const router = useRouter()
  const pathname = usePathname()
  const [user, setUser] = useState<User | null>(null)
  const [groups, setGroups] = useState<Group[]>([])
  const [invites, setInvites] = useState<Invite[]>([])
  const [scope, setScopeState] = useState<Scope | null>(null)

  const toLogin = useCallback(() => {
    const next = window.location.pathname + window.location.search
    router.replace(`/login?next=${encodeURIComponent(next)}`)
  }, [router])

  const reload = useCallback(async () => {
    let me: User
    try {
      me = await authApi.me()
    } catch {
      return // a 401 already fired the redirect; anything else: try again later
    }
    const isAdmin = me.role === "admin"
    const [gs, inv] = await Promise.all([
      groupsApi.list(isAdmin).catch(() => null),
      invitesApi.mine().catch(() => null),
    ])
    setUser(me)
    if (gs) {
      setGroups(gs)
      setScopeState((current) => {
        if (current === "all" && isAdmin) return current
        if (typeof current === "number" && gs.some((g) => g.id === current)) return current
        return pickScope(gs, isAdmin, localStorage.getItem(SCOPE_KEY))
      })
    }
    if (inv) setInvites(inv)
  }, [])

  useEffect(() => {
    window.addEventListener(UNAUTHORIZED_EVENT, toLogin)
    return () => window.removeEventListener(UNAUTHORIZED_EVENT, toLogin)
  }, [toLogin])

  // Load now, again on every page change (new invites, approvals), and every 20 s.
  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect -- loading data
    reload()
  }, [reload, pathname])
  useEffect(() => {
    const t = setInterval(() => {
      if (document.visibilityState === "visible") reload()
    }, 20_000)
    return () => clearInterval(t)
  }, [reload])

  const setScope = useCallback((s: Scope) => {
    localStorage.setItem(SCOPE_KEY, String(s))
    setScopeState(s)
  }, [])

  const logout = useCallback(async () => {
    await authApi.logout().catch(() => {})
    localStorage.removeItem(SCOPE_KEY)
    router.replace("/login")
  }, [router])

  const value = useMemo<Session | null>(() => {
    if (!user) return null
    const isAdmin = user.role === "admin"
    const group = typeof scope === "number" ? (groups.find((g) => g.id === scope) ?? null) : null
    return {
      user,
      isAdmin,
      groups,
      invites,
      scope,
      group,
      groupId: typeof scope === "number" ? scope : undefined,
      setScope,
      can: (permission, groupId) => {
        if (isAdmin) return true
        const g = groups.find((x) => x.id === (groupId ?? group?.id))
        return !!g?.permissions.includes(permission)
      },
      reload,
      logout,
    }
  }, [user, groups, invites, scope, setScope, reload, logout])

  if (!value) return fallback
  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>
}
