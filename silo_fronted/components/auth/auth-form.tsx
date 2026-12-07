"use client"

import { useState } from "react"
import Link from "next/link"
import { useRouter, useSearchParams } from "next/navigation"

import { Button } from "@/components/ui/button"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { ApiError, authApi } from "@/lib/api"

/** Only go back to a page of this app (no open redirect to another site). */
function safeNext(next: string | null) {
  return next && next.startsWith("/") && !next.startsWith("//") ? next : null
}

export function AuthForm({ mode }: { mode: "login" | "signup" }) {
  const router = useRouter()
  const params = useSearchParams()
  const next = safeNext(params.get("next"))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const signup = mode === "signup"

  async function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const f = new FormData(e.currentTarget)
    const email = String(f.get("email") ?? "")
    const password = String(f.get("password") ?? "")
    if (signup && password !== String(f.get("confirm") ?? "")) {
      setError("The two passwords are different.")
      return
    }
    setBusy(true)
    setError(null)
    try {
      if (signup) {
        await authApi.signup(email, String(f.get("name") ?? ""), password)
        // A new account has no group yet: create one or accept an invite.
        router.replace(next ?? "/groups")
      } else {
        await authApi.login(email, password)
        router.replace(next ?? "/")
      }
    } catch (err) {
      setError(err instanceof ApiError ? (err.detail ?? err.title) : String(err))
      setBusy(false)
    }
  }

  const other = signup ? "/login" : "/signup"
  const otherHref = next ? `${other}?next=${encodeURIComponent(next)}` : other
  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-xl">{signup ? "Create an account" : "Log in"}</CardTitle>
        <CardDescription>
          {signup
            ? "Then create a group, or accept an invitation to one."
            : "Use the email and password of your Silo account."}
        </CardDescription>
      </CardHeader>
      <CardContent>
        <form onSubmit={submit} className="grid gap-4">
          {signup && (
            <div className="grid gap-1.5">
              <Label htmlFor="name">Name</Label>
              <Input id="name" name="name" autoComplete="name" required maxLength={100} />
            </div>
          )}
          <div className="grid gap-1.5">
            <Label htmlFor="email">Email</Label>
            <Input id="email" name="email" type="email" autoComplete="email" required />
          </div>
          <div className="grid gap-1.5">
            <Label htmlFor="password">Password</Label>
            <Input
              id="password"
              name="password"
              type="password"
              autoComplete={signup ? "new-password" : "current-password"}
              required
              minLength={signup ? 8 : undefined}
              maxLength={128}
            />
            {signup && <p className="text-xs text-muted-foreground">At least 8 characters.</p>}
          </div>
          {signup && (
            <div className="grid gap-1.5">
              <Label htmlFor="confirm">Confirm password</Label>
              <Input id="confirm" name="confirm" type="password" autoComplete="new-password" required />
            </div>
          )}
          {error && <p className="text-sm text-destructive">{error}</p>}
          <Button type="submit" disabled={busy}>
            {busy ? (signup ? "Creating…" : "Logging in…") : signup ? "Create account" : "Log in"}
          </Button>
          <p className="text-center text-sm text-muted-foreground">
            {signup ? "Already have an account? " : "No account yet? "}
            <Link href={otherHref} className="text-foreground underline underline-offset-4">
              {signup ? "Log in" : "Sign up"}
            </Link>
          </p>
        </form>
      </CardContent>
    </Card>
  )
}
