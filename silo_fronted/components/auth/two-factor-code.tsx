"use client"

import { useState } from "react"
import { REGEXP_ONLY_DIGITS } from "input-otp"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { InputOTP, InputOTPGroup, InputOTPSeparator, InputOTPSlot } from "@/components/ui/input-otp"
import { Label } from "@/components/ui/label"
import type { TwoFactorCode } from "@/lib/api"

/**
 * The 6-digit code from the authenticator app (sent as soon as it's
 * complete), or, with allowRecovery, one of the recovery codes instead.
 */
export function TwoFactorCodeForm({
  onSubmit,
  submitLabel,
  allowRecovery = true,
  autoFocus = true,
}: {
  /** Throws to say the code was wrong (the field is cleared). */
  onSubmit: (code: TwoFactorCode) => Promise<void>
  submitLabel: string
  allowRecovery?: boolean
  autoFocus?: boolean
}) {
  const [recovery, setRecovery] = useState(false)
  const [code, setCode] = useState("")
  const [busy, setBusy] = useState(false)

  async function send(value = code) {
    if (busy) return
    setBusy(true)
    try {
      await onSubmit(recovery ? { recoveryCode: value } : { code: value })
    } catch {
      setCode("")
    } finally {
      setBusy(false)
    }
  }

  return (
    <form
      className="grid gap-3"
      onSubmit={(e) => {
        e.preventDefault()
        send()
      }}
    >
      {recovery ? (
        <div className="grid gap-1.5">
          <Label htmlFor="recovery-code">Recovery code</Label>
          <Input
            id="recovery-code"
            value={code}
            onChange={(e) => setCode(e.target.value)}
            placeholder="xxxxx-xxxxx"
            autoComplete="off"
            autoFocus={autoFocus}
            className="font-mono"
            required
          />
          <p className="text-xs text-muted-foreground">Each recovery code works once.</p>
        </div>
      ) : (
        <div className="grid justify-center gap-1.5">
          <Label htmlFor="otp-code" className="sr-only">
            Code from your authenticator app
          </Label>
          <InputOTP
            id="otp-code"
            maxLength={6}
            pattern={REGEXP_ONLY_DIGITS}
            value={code}
            onChange={setCode}
            onComplete={(v: string) => send(v)}
            autoComplete="one-time-code"
            inputMode="numeric"
            autoFocus={autoFocus}
            disabled={busy}
          >
            <InputOTPGroup>
              <InputOTPSlot index={0} />
              <InputOTPSlot index={1} />
              <InputOTPSlot index={2} />
            </InputOTPGroup>
            <InputOTPSeparator />
            <InputOTPGroup>
              <InputOTPSlot index={3} />
              <InputOTPSlot index={4} />
              <InputOTPSlot index={5} />
            </InputOTPGroup>
          </InputOTP>
        </div>
      )}
      <Button type="submit" disabled={busy || (recovery ? code.trim().length < 10 : code.length !== 6)}>
        {busy ? "Checking…" : submitLabel}
      </Button>
      {allowRecovery && (
        <Button
          type="button"
          variant="link"
          size="sm"
          className="justify-self-center"
          onClick={() => {
            setRecovery(!recovery)
            setCode("")
          }}
        >
          {recovery ? "Use the code from the app" : "Lost your phone? Use a recovery code"}
        </Button>
      )}
    </form>
  )
}
