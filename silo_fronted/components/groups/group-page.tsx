"use client"

import { useEffect, useState } from "react"
import Link from "next/link"
import { useParams, useRouter } from "next/navigation"
import {
  ArrowLeftIcon,
  BanIcon,
  ContainerIcon,
  CrownIcon,
  LogOutIcon,
  MailIcon,
  PencilIcon,
  QrCodeIcon,
  Trash2Icon,
  UndoIcon,
  UserMinusIcon,
  XIcon,
} from "lucide-react"
import { toast } from "sonner"

import { GroupReviewActions } from "@/components/admin/group-review-actions"
import { QuotaDialog } from "@/components/admin/quota-dialog"
import { ErrorCard } from "@/components/container-list"
import { GroupStatusBadge } from "@/components/groups/group-status-badge"
import { GroupStatusNotice } from "@/components/groups/group-notice"
import { useSession } from "@/components/session-provider"
import { QrShare } from "@/components/qr-share"
import { SimpleSelect } from "@/components/simple-select"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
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
import { Skeleton } from "@/components/ui/skeleton"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { Textarea } from "@/components/ui/textarea"
import { usePoll } from "@/hooks/use-poll"
import { groupsApi, roleLabel, type Group, type GroupMember, type Invite } from "@/lib/api"
import { formatDateTime, formatRelative } from "@/lib/format"
import { toastError } from "@/lib/toast"

const roleOptions = [
  { value: "coowner", label: "Co-owner" },
  { value: "supervisor", label: "Supervisor (read only)" },
]

/** One group: its settings, members and invitations. */
export function GroupPage() {
  const { id } = useParams<{ id: string }>()
  const groupId = Number(id)
  const session = useSession()
  const router = useRouter()
  const group = usePoll(() => groupsApi.get(groupId), 10000)
  const members = usePoll(() => groupsApi.members(groupId), 10000)
  const g = group.data
  const manage = !!g?.permissions.includes("manageMembers")
  const invites = usePoll(() => (manage ? groupsApi.invites(groupId) : Promise.resolve([] as Invite[])), 10000)
  // The invites need the owner's rights, known once the group has loaded.
  const reloadInvites = invites.reload
  useEffect(() => {
    if (manage) reloadInvites()
  }, [manage, reloadInvites])
  const reload = () => {
    group.reload()
    members.reload()
    invites.reload()
    session.reload()
  }

  if (group.error && !g) return <ErrorCard error={group.error} />
  if (!g) return <Skeleton className="h-64 w-full" />

  const isMember = g.myRole !== "" && g.myRole !== "admin"
  return (
    <div className="grid gap-6">
      <Link href="/groups" className="flex w-fit items-center gap-1 text-sm text-muted-foreground hover:text-foreground">
        <ArrowLeftIcon className="size-4" /> Groups
      </Link>

      <Card>
        <CardHeader className="flex flex-wrap items-start justify-between gap-4">
          <div className="grid gap-1">
            <CardTitle className="flex flex-wrap items-center gap-3 text-2xl">
              {g.name} <GroupStatusBadge status={g.status} />
            </CardTitle>
            <CardDescription>{g.description || "No description."}</CardDescription>
            <div className="flex items-center gap-2 text-sm text-muted-foreground">
              Your role: <Badge variant="secondary">{roleLabel[g.myRole] ?? g.myRole}</Badge>
            </div>
          </div>
          <div className="flex flex-wrap gap-2">
            <Button
              size="sm"
              onClick={() => {
                session.setScope(g.id)
                router.push("/")
              }}
            >
              <ContainerIcon /> Containers
            </Button>
            {g.permissions.includes("manageGroup") && <EditGroupDialog group={g} onChanged={reload} />}
            {session.isAdmin && (
              <>
                <GroupReviewActions group={g} onChanged={reload} />
                <QuotaDialog group={g} onChanged={reload} />
              </>
            )}
          </div>
        </CardHeader>
        <CardContent>
          <dl className="grid grid-cols-2 gap-x-6 gap-y-4 sm:grid-cols-5">
            {(
              [
                ["Containers", `${g.containerCount} / ${g.maxContainers}`],
                ["Memory per container", g.maxMemory],
                ["CPU per container", `${g.maxCpuPercent}%`],
                ["Processes per container", g.maxPids],
                ["Created", formatDateTime(g.createdAt)],
              ] as const
            ).map(([label, value]) => (
              <div key={label} className="grid gap-0.5">
                <dt className="text-xs text-muted-foreground">{label}</dt>
                <dd className="text-sm">{value}</dd>
              </div>
            ))}
          </dl>
        </CardContent>
      </Card>

      <GroupStatusNotice group={g} />

      <MembersCard group={g} members={members.data} manage={manage} onChanged={reload} />

      {manage && <InvitesCard group={g} invites={invites.data} onChanged={reload} />}

      {(isMember || g.permissions.includes("manageGroup")) && (
        <DangerZone group={g} isMember={isMember} onLeft={() => router.push("/groups")} />
      )}
    </div>
  )
}

function EditGroupDialog({ group, onChanged }: { group: Group; onChanged: () => void }) {
  const [open, setOpen] = useState(false)
  async function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const f = new FormData(e.currentTarget)
    try {
      await groupsApi.update(group.id, {
        name: String(f.get("name") ?? ""),
        description: String(f.get("description") ?? ""),
      })
      toast.success("Group saved")
      setOpen(false)
      onChanged()
    } catch (err) {
      toastError("Save group", err)
    }
  }
  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger render={<Button variant="outline" size="sm" />}>
        <PencilIcon /> Edit
      </DialogTrigger>
      <DialogContent>
        <form onSubmit={submit} className="grid gap-4">
          <DialogHeader>
            <DialogTitle>Edit {group.name}</DialogTitle>
          </DialogHeader>
          <div className="grid gap-1.5">
            <Label htmlFor="name">Name</Label>
            <Input id="name" name="name" defaultValue={group.name} required minLength={2} maxLength={64} />
          </div>
          <div className="grid gap-1.5">
            <Label htmlFor="description">Description</Label>
            <Textarea id="description" name="description" defaultValue={group.description} maxLength={500} />
          </div>
          <DialogFooter>
            <Button type="submit">Save</Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

type MemberAction = { kind: "kick" | "block" | "owner"; member: GroupMember }

function MembersCard({
  group,
  members,
  manage,
  onChanged,
}: {
  group: Group
  members: GroupMember[] | undefined
  manage: boolean
  onChanged: () => void
}) {
  const { user } = useSession()
  const [confirm, setConfirm] = useState<MemberAction | null>(null)

  async function run(label: string, fn: () => Promise<unknown>, done: string) {
    try {
      await fn()
      toast.success(done)
      onChanged()
    } catch (err) {
      toastError(label, err)
    }
  }

  const texts = {
    kick: (m: GroupMember) => ({
      title: `Remove ${m.name} from ${group.name}?`,
      body: "They lose access to the group's containers at once. You can invite them again later.",
      action: "Remove",
    }),
    block: (m: GroupMember) => ({
      title: `Block ${m.name}?`,
      body: "They lose access at once and can't be invited again until you unblock them.",
      action: "Block",
    }),
    owner: (m: GroupMember) => ({
      title: `Make ${m.name} the owner?`,
      body: "There is one owner per group. You become a co-owner and can't manage members anymore.",
      action: "Give ownership",
    }),
  }
  const c = confirm ? texts[confirm.kind](confirm.member) : null

  return (
    <Card>
      <CardHeader>
        <CardTitle>Members</CardTitle>
        <CardDescription>
          Owner: everything, including members. Co-owner: all container work (create, delete,
          start, stop, limits, shell, packages). Supervisor: read only (containers, monitor, logs,
          exports).
        </CardDescription>
      </CardHeader>
      <CardContent className="px-0">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead className="pl-4">Name</TableHead>
              <TableHead>Role</TableHead>
              <TableHead className="hidden md:table-cell">Joined</TableHead>
              {manage && <TableHead className="pr-4 text-right">Actions</TableHead>}
            </TableRow>
          </TableHeader>
          <TableBody>
            {!members && (
              <TableRow>
                <TableCell colSpan={4} className="px-4">
                  <Skeleton className="h-6 w-full" />
                </TableCell>
              </TableRow>
            )}
            {members?.map((m) => (
              <TableRow key={m.userId} className={m.blocked ? "opacity-60" : undefined}>
                <TableCell className="pl-4">
                  <div className="font-medium">
                    {m.name} {m.userId === user.id && <span className="text-muted-foreground">(you)</span>}
                  </div>
                  <div className="text-xs text-muted-foreground">{m.email}</div>
                </TableCell>
                <TableCell>
                  {m.blocked ? (
                    <Badge variant="destructive">Blocked</Badge>
                  ) : manage && m.role !== "owner" ? (
                    <SimpleSelect
                      size="sm"
                      className="w-48"
                      options={roleOptions}
                      value={m.role}
                      onChange={(role) =>
                        run("Change role", () => groupsApi.setRole(group.id, m.userId, role), `${m.name} is now ${roleLabel[role]}`)
                      }
                    />
                  ) : (
                    <Badge variant={m.role === "owner" ? "default" : "secondary"}>{roleLabel[m.role]}</Badge>
                  )}
                </TableCell>
                <TableCell className="hidden text-muted-foreground md:table-cell" title={formatDateTime(m.joinedAt)}>
                  {formatRelative(m.joinedAt)}
                </TableCell>
                {manage && (
                  <TableCell className="pr-4">
                    <div className="flex justify-end gap-1">
                      {m.blocked ? (
                        <Button
                          size="sm"
                          variant="outline"
                          onClick={() =>
                            run("Unblock", () => groupsApi.unblock(group.id, m.userId), `${m.name} unblocked: invite them again to give access`)
                          }
                        >
                          <UndoIcon /> Unblock
                        </Button>
                      ) : (
                        m.role !== "owner" && (
                          <>
                            <Button size="sm" variant="ghost" onClick={() => setConfirm({ kind: "owner", member: m })}>
                              <CrownIcon /> Make owner
                            </Button>
                            <Button size="sm" variant="ghost" onClick={() => setConfirm({ kind: "kick", member: m })}>
                              <UserMinusIcon /> Remove
                            </Button>
                            <Button size="sm" variant="ghost" className="text-destructive" onClick={() => setConfirm({ kind: "block", member: m })}>
                              <BanIcon /> Block
                            </Button>
                          </>
                        )
                      )}
                    </div>
                  </TableCell>
                )}
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </CardContent>
      <AlertDialog open={confirm !== null} onOpenChange={(o) => !o && setConfirm(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{c?.title}</AlertDialogTitle>
            <AlertDialogDescription>{c?.body}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              variant={confirm?.kind === "owner" ? "default" : "destructive"}
              onClick={() => {
                const a = confirm
                setConfirm(null)
                if (!a) return
                const m = a.member
                if (a.kind === "kick") run("Remove", () => groupsApi.kick(group.id, m.userId), `${m.name} removed`)
                if (a.kind === "block") run("Block", () => groupsApi.block(group.id, m.userId), `${m.name} blocked`)
                if (a.kind === "owner") run("Give ownership", () => groupsApi.setRole(group.id, m.userId, "owner"), `${m.name} is now the owner`)
              }}
            >
              {c?.action}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </Card>
  )
}

const inviteStatus: Record<string, "secondary" | "outline" | "destructive" | "default"> = {
  pending: "default",
  accepted: "secondary",
  declined: "outline",
  revoked: "outline",
  expired: "outline",
}

function InvitesCard({
  group,
  invites,
  onChanged,
}: {
  group: Group
  invites: Invite[] | undefined
  onChanged: () => void
}) {
  const [role, setRole] = useState("supervisor")
  const [busy, setBusy] = useState(false)
  // The link + QR code to show: right after inviting, or a new one for a pending invite.
  const [share, setShare] = useState<{ email: string; link: string; qrPng: string; note: string } | null>(null)

  async function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const form = e.currentTarget
    const email = String(new FormData(form).get("email") ?? "")
    setBusy(true)
    try {
      const r = await groupsApi.invite(group.id, email, role)
      setShare({
        email: r.invite.email,
        link: r.link,
        qrPng: r.qrPng,
        note: r.emailSent
          ? "The email is on its way. You can also share this link or QR code."
          : `The email couldn't be sent (${r.emailError ?? "unknown error"}). Share this link or QR code instead; the invitation also shows under their Notifications.`,
      })
      form.reset()
      onChanged()
    } catch (err) {
      toastError("Invite", err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>Invitations</CardTitle>
        <CardDescription>
          The person gets an email with a link, and sees the invitation under Notifications. You
          also get the link and a QR code to share another way. Only an account with that email
          address can accept it. Links expire after 7 days.
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        <form onSubmit={submit} className="flex flex-wrap items-end gap-3">
          <div className="grid flex-1 gap-1.5">
            <Label htmlFor="invite-email">Email</Label>
            <Input id="invite-email" name="email" type="email" required placeholder="name@example.com" className="min-w-56" />
          </div>
          <div className="grid gap-1.5">
            <Label htmlFor="invite-role">Role</Label>
            <SimpleSelect id="invite-role" options={roleOptions} value={role} onChange={setRole} className="w-52" />
          </div>
          <Button type="submit" disabled={busy}>
            <MailIcon /> {busy ? "Sending…" : "Invite"}
          </Button>
        </form>
        {invites && invites.length > 0 && (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Email</TableHead>
                <TableHead>Role</TableHead>
                <TableHead>Status</TableHead>
                <TableHead className="hidden md:table-cell">Sent</TableHead>
                <TableHead className="text-right" />
              </TableRow>
            </TableHeader>
            <TableBody>
              {invites.map((i) => (
                <TableRow key={i.id}>
                  <TableCell>{i.email}</TableCell>
                  <TableCell>{roleLabel[i.role]}</TableCell>
                  <TableCell>
                    <Badge variant={inviteStatus[i.status] ?? "outline"}>{i.status}</Badge>
                  </TableCell>
                  <TableCell className="hidden text-muted-foreground md:table-cell" title={formatDateTime(i.createdAt)}>
                    {formatRelative(i.createdAt)}
                    {i.invitedByName && ` by ${i.invitedByName}`}
                  </TableCell>
                  <TableCell className="text-right">
                    {(i.status === "pending" || i.status === "expired") && (
                      <Button
                        size="sm"
                        variant="ghost"
                        title="Makes a new link (the previous one stops working), valid 7 days"
                        onClick={async () => {
                          try {
                            const l = await groupsApi.renewInviteLink(group.id, i.id)
                            setShare({
                              email: i.email,
                              link: l.link,
                              qrPng: l.qrPng,
                              note: "A new link, valid 7 days. The previous link no longer works.",
                            })
                            onChanged()
                          } catch (err) {
                            toastError("New link", err)
                          }
                        }}
                      >
                        <QrCodeIcon /> Link / QR
                      </Button>
                    )}
                    {i.status === "pending" && (
                      <Button
                        size="sm"
                        variant="ghost"
                        onClick={async () => {
                          try {
                            await groupsApi.revokeInvite(group.id, i.id)
                            toast.success(`Invitation to ${i.email} revoked`)
                            onChanged()
                          } catch (err) {
                            toastError("Revoke", err)
                          }
                        }}
                      >
                        <XIcon /> Revoke
                      </Button>
                    )}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </CardContent>
      <Dialog open={share !== null} onOpenChange={(open) => !open && setShare(null)}>
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>Invitation for {share?.email}</DialogTitle>
            <DialogDescription>
              {share?.note} Only an account with this email address can accept it: they log in or
              sign up, then accept.
            </DialogDescription>
          </DialogHeader>
          {share && (
            <QrShare qrPng={share.qrPng} link={share.link} fileName={`silo-invite-${group.name.replace(/[^\w-]+/g, "-")}.png`} />
          )}
        </DialogContent>
      </Dialog>
    </Card>
  )
}

function DangerZone({ group, isMember, onLeft }: { group: Group; isMember: boolean; onLeft: () => void }) {
  const session = useSession()
  const [ask, setAsk] = useState<"leave" | "delete" | null>(null)
  const owner = group.myRole === "owner"

  async function act() {
    const what = ask
    setAsk(null)
    try {
      if (what === "leave") {
        await groupsApi.leave(group.id)
        toast.success(`You left ${group.name}`)
      } else {
        await groupsApi.remove(group.id)
        toast.success(`${group.name} deleted`)
      }
      await session.reload()
      onLeft()
    } catch (err) {
      toastError(what === "leave" ? "Leave" : "Delete group", err)
    }
  }

  return (
    <Card className="border-destructive/30">
      <CardHeader>
        <CardTitle>Leave or delete</CardTitle>
        <CardDescription>
          {owner
            ? "As the owner you can't leave: give the ownership to another member first, or delete the group."
            : "Leaving removes your access to the group's containers."}
        </CardDescription>
      </CardHeader>
      <CardContent className="flex flex-wrap gap-2">
        {isMember && !owner && (
          <Button variant="outline" onClick={() => setAsk("leave")}>
            <LogOutIcon /> Leave group
          </Button>
        )}
        {group.permissions.includes("manageGroup") && (
          <Button variant="destructive" onClick={() => setAsk("delete")}>
            <Trash2Icon /> Delete group
          </Button>
        )}
      </CardContent>
      <AlertDialog open={ask !== null} onOpenChange={(o) => !o && setAsk(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{ask === "leave" ? `Leave ${group.name}?` : `Delete ${group.name}?`}</AlertDialogTitle>
            <AlertDialogDescription>
              {ask === "leave"
                ? "You will need a new invitation to come back."
                : `This deletes its ${group.containerCount} container(s) with their files and logs, its members and invitations. It can't be undone.`}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction variant="destructive" onClick={act}>
              {ask === "leave" ? "Leave" : "Delete"}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </Card>
  )
}
