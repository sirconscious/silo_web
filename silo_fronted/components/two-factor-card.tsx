"use client"

import { useCallback, useEffect, useState } from "react"
import { CopyIcon, DownloadIcon, KeyRoundIcon, ShieldCheckIcon, ShieldOffIcon } from "lucide-react"
import { toast } from "sonner"

import { TwoFactorCodeForm } from "@/components/auth/two-factor-code"
import { copyText } from "@/components/qr-share"
import { useSession } from "@/components/session-provider"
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
} from "@/components/ui/dialog"
import { Skeleton } from "@/components/ui/skeleton"
import { authApi, type TwoFactorCode, type TwoFactorSetup, type TwoFactorStatus } from "@/lib/api"
import { formatDateTime } from "@/lib/format"
import { toastError } from "@/lib/toast"

type Step =
  | { kind: "setup"; setup: TwoFactorSetup }
  | { kind: "codes"; codes: string[]; fresh: boolean }
  | { kind: "regenerate" }
  | { kind: "disable" }

/** Account page: turn two-factor login on or off, recovery codes. */
export function TwoFactorCard() {
  const session = useSession()
  const [status, setStatus] = useState<TwoFactorStatus | null>(null)
  const [step, setStep] = useState<Step | null>(null)

  const load = useCallback(async () => {
    try {
      setStatus(await authApi.twoFactor())
    } catch (err) {
      toastError("Two-factor status", err)
    }
  }, [])
  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect -- loading data
    load()
  }, [load])

  async function start() {
    try {
      setStep({ kind: "setup", setup: await authApi.twoFactorSetup() })
    } catch (err) {
      toastError("Two-factor setup", err)
    }
  }

  // Each of these throws on a wrong code, so the code form clears itself.
  async function enable(code: TwoFactorCode) {
    if (!("code" in code)) return
    try {
      const r = await authApi.twoFactorEnable(code.code)
      setStep({ kind: "codes", codes: r.recoveryCodes, fresh: true })
      toast.success("Two-factor login is on", { description: "Your other sessions were logged out." })
      load()
      session.reload()
    } catch (err) {
      toastError("Turn on", err)
      throw err
    }
  }

  async function regenerate(code: TwoFactorCode) {
    try {
      const r = await authApi.newRecoveryCodes(code)
      setStep({ kind: "codes", codes: r.recoveryCodes, fresh: false })
      load()
    } catch (err) {
      toastError("New recovery codes", err)
      throw err
    }
  }

  async function disable(code: TwoFactorCode) {
    try {
      await authApi.twoFactorDisable(code)
      setStep(null)
      toast.success("Two-factor login is off")
      load()
      session.reload()
    } catch (err) {
      toastError("Turn off", err)
      throw err
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          Two-factor login
          {status && (
            <Badge variant={status.enabled ? "default" : "outline"}>{status.enabled ? "On" : "Off"}</Badge>
          )}
        </CardTitle>
        <CardDescription>
          After your password, logging in also asks for a 6-digit code from an authenticator app on
          your phone (Google Authenticator, Authy, Microsoft Authenticator, 1Password…).
        </CardDescription>
      </CardHeader>
      <CardContent>
        {!status ? (
          <Skeleton className="h-9 w-40" />
        ) : status.enabled ? (
          <div className="flex flex-wrap items-center gap-3">
            <p className="flex-1 text-sm text-muted-foreground">
              On since {status.enabledAt ? formatDateTime(status.enabledAt) : "?"} ·{" "}
              <span className={status.recoveryCodesLeft <= 2 ? "font-medium text-destructive" : undefined}>
                {status.recoveryCodesLeft} recovery code{status.recoveryCodesLeft === 1 ? "" : "s"} left
              </span>
            </p>
            <Button variant="outline" onClick={() => setStep({ kind: "regenerate" })}>
              <KeyRoundIcon /> New recovery codes
            </Button>
            <Button variant="outline" onClick={() => setStep({ kind: "disable" })}>
              <ShieldOffIcon /> Turn off
            </Button>
          </div>
        ) : (
          <Button onClick={start}>
            <ShieldCheckIcon /> Turn on
          </Button>
        )}
      </CardContent>

      <Dialog open={step !== null} onOpenChange={(open) => !open && step?.kind !== "codes" && setStep(null)}>
        <DialogContent className="sm:max-w-md" showCloseButton={step?.kind !== "codes"}>
          {step?.kind === "setup" && (
            <>
              <DialogHeader>
                <DialogTitle>Scan with your authenticator app</DialogTitle>
                <DialogDescription>
                  In the app, add an account and scan this QR code. Then type the 6-digit code it
                  shows to confirm.
                </DialogDescription>
              </DialogHeader>
              <div className="mx-auto rounded-lg border bg-white p-2">
                {/* eslint-disable-next-line @next/next/no-img-element -- a data: URI */}
                <img src={step.setup.qrPng} alt="QR code for the authenticator app" width={208} height={208} className="size-52" />
              </div>
              <div className="grid gap-1 text-center text-xs text-muted-foreground">
                Can&apos;t scan? Type this key in the app (time-based):
                <button
                  type="button"
                  className="font-mono text-sm text-foreground"
                  onClick={() => copyText(step.setup.secret.replaceAll(" ", ""), "Key copied")}
                  title="Copy"
                >
                  {step.setup.secret}
                </button>
              </div>
              <TwoFactorCodeForm onSubmit={enable} submitLabel="Turn on" allowRecovery={false} />
            </>
          )}
          {step?.kind === "codes" && <RecoveryCodes codes={step.codes} fresh={step.fresh} onDone={() => setStep(null)} />}
          {(step?.kind === "regenerate" || step?.kind === "disable") && (
            <>
              <DialogHeader>
                <DialogTitle>{step.kind === "disable" ? "Turn off two-factor login" : "New recovery codes"}</DialogTitle>
                <DialogDescription>
                  {step.kind === "disable"
                    ? "Enter a code from your app (or a recovery code). Logging in will only ask for your password."
                    : "Enter a code from your app. You get 10 new recovery codes, and the old ones stop working."}
                </DialogDescription>
              </DialogHeader>
              <TwoFactorCodeForm
                onSubmit={step.kind === "disable" ? disable : regenerate}
                submitLabel={step.kind === "disable" ? "Turn off" : "Make new codes"}
              />
            </>
          )}
        </DialogContent>
      </Dialog>
    </Card>
  )
}

function RecoveryCodes({ codes, fresh, onDone }: { codes: string[]; fresh: boolean; onDone: () => void }) {
  const text = codes.join("\n")
  const file = `data:text/plain;charset=utf-8,${encodeURIComponent(
    `Silo recovery codes (each works once)\n\n${text}\n`,
  )}`
  return (
    <>
      <DialogHeader>
        <DialogTitle>{fresh ? "Save your recovery codes" : "Your new recovery codes"}</DialogTitle>
        <DialogDescription>
          If you lose your phone, each of these codes lets you log in once. Keep them somewhere
          safe: they won&apos;t be shown again.
        </DialogDescription>
      </DialogHeader>
      <ul className="grid grid-cols-2 gap-2 rounded-lg border bg-muted/40 p-3 font-mono text-sm">
        {codes.map((c) => (
          <li key={c} className="text-center">
            {c}
          </li>
        ))}
      </ul>
      <div className="flex gap-2">
        <Button variant="outline" className="flex-1" onClick={() => copyText(text, "Recovery codes copied")}>
          <CopyIcon /> Copy
        </Button>
        <Button variant="outline" className="flex-1" nativeButton={false} render={<a href={file} download="silo-recovery-codes.txt" />}>
          <DownloadIcon /> Download
        </Button>
      </div>
      <DialogFooter>
        <Button onClick={onDone}>I saved them</Button>
      </DialogFooter>
    </>
  )
}
