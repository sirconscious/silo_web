"use client"

import { UserIcon } from "lucide-react"
import { toast } from "sonner"

import { useSession } from "@/components/session-provider"
import { TwoFactorCard } from "@/components/two-factor-card"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { authApi, roleLabel } from "@/lib/api"
import { formatDateTime } from "@/lib/format"
import { toastError } from "@/lib/toast"

/** The user's name, password and two-factor login. */
export function AccountPage() {
  const session = useSession()
  const u = session.user

  async function saveName(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    try {
      await authApi.updateProfile(String(new FormData(e.currentTarget).get("name") ?? ""))
      toast.success("Name saved")
      session.reload()
    } catch (err) {
      toastError("Save name", err)
    }
  }

  async function changePassword(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const form = e.currentTarget
    const f = new FormData(form)
    const next = String(f.get("new") ?? "")
    if (next !== String(f.get("confirm") ?? "")) {
      toast.error("The two new passwords are different")
      return
    }
    try {
      await authApi.changePassword(String(f.get("current") ?? ""), next)
      toast.success("Password changed", { description: "Your other sessions were logged out." })
      form.reset()
    } catch (err) {
      toastError("Change password", err)
    }
  }

  return (
    <div className="grid max-w-2xl gap-6">
      <div>
        <h1 className="font-heading flex items-center gap-2 text-2xl font-semibold tracking-tight">
          <UserIcon className="size-6" /> Account
        </h1>
        <p className="text-sm text-muted-foreground">
          {u.email} · {u.role === "admin" ? "site administrator" : "user"} · member since{" "}
          {formatDateTime(u.createdAt)}
        </p>
      </div>
      <Card>
        <CardHeader>
          <CardTitle>Name</CardTitle>
        </CardHeader>
        <CardContent>
          <form onSubmit={saveName} className="flex items-end gap-3">
            <div className="grid flex-1 gap-1.5">
              <Label htmlFor="name">Shown to the members of your groups</Label>
              <Input id="name" name="name" defaultValue={u.name} required maxLength={100} />
            </div>
            <Button type="submit">Save</Button>
          </form>
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>Password</CardTitle>
          <CardDescription>Changing it logs out your other sessions.</CardDescription>
        </CardHeader>
        <CardContent>
          <form onSubmit={changePassword} className="grid gap-3 sm:grid-cols-3">
            <div className="grid gap-1.5">
              <Label htmlFor="current">Current</Label>
              <Input id="current" name="current" type="password" autoComplete="current-password" required />
            </div>
            <div className="grid gap-1.5">
              <Label htmlFor="new">New</Label>
              <Input id="new" name="new" type="password" autoComplete="new-password" minLength={8} maxLength={128} required />
            </div>
            <div className="grid gap-1.5">
              <Label htmlFor="confirm">Confirm new</Label>
              <Input id="confirm" name="confirm" type="password" autoComplete="new-password" required />
            </div>
            <div className="sm:col-span-3">
              <Button type="submit">Change password</Button>
            </div>
          </form>
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>Groups</CardTitle>
        </CardHeader>
        <CardContent className="grid gap-1 text-sm">
          {session.groups.filter((g) => g.myRole && g.myRole !== "admin").length === 0 && (
            <span className="text-muted-foreground">None yet.</span>
          )}
          {session.groups
            .filter((g) => g.myRole && g.myRole !== "admin")
            .map((g) => (
              <div key={g.id} className="flex justify-between">
                <span>{g.name}</span>
                <span className="text-muted-foreground">{roleLabel[g.myRole]}</span>
              </div>
            ))}
        </CardContent>
      </Card>
      <TwoFactorCard />
    </div>
  )
}
