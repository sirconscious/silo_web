"use client"

import { useState } from "react"
import { CheckIcon, ChevronRightIcon, CopyIcon } from "lucide-react"
import { toast } from "sonner"

import { ApiError } from "@/lib/api"

const hints: Record<number, string> = {
  503: "The API isn't running as root. Start it with sudo.",
}

/**
 * Shows an API error as a toast. An engine failure (the API sends a "code",
 * e.g. out_of_memory) reads as a plain sentence with what to do, and the raw
 * script output sits in a collapsed "Details" section. Other errors show the
 * problem title, then its detail.
 */
export function toastError(action: string, err: unknown) {
  if (err instanceof ApiError && err.code) {
    toast.error(`${action} failed: ${err.title}`, {
      description: <ErrorBody message={err.detail} raw={err.output} />,
      // Long enough to read, and to open the details.
      duration: err.output ? 20_000 : 10_000,
      closeButton: true,
    })
  } else if (err instanceof ApiError) {
    const description = [err.detail, hints[err.status]].filter(Boolean).join(" ")
    const code = err.status ? ` (${err.status})` : ""
    toast.error(`${action} failed${code}: ${err.title}`, {
      description: description || undefined,
    })
  } else {
    toast.error(`${action} failed`, {
      description: err instanceof Error ? err.message : String(err),
    })
  }
}

/** The plain message, then the raw output, collapsed. */
function ErrorBody({ message, raw }: { message?: string; raw?: string }) {
  const [open, setOpen] = useState(false)
  const [copied, setCopied] = useState(false)

  async function copy() {
    if (!raw) return
    await navigator.clipboard.writeText(raw)
    setCopied(true)
    setTimeout(() => setCopied(false), 1500)
  }

  return (
    <div className="grid gap-2">
      {message && <p>{message}</p>}
      {raw && (
        <div className="grid gap-1.5">
          <div className="flex items-center justify-between gap-2">
            <button
              type="button"
              className="inline-flex items-center gap-1 text-xs font-medium text-muted-foreground hover:text-foreground"
              aria-expanded={open}
              onClick={() => setOpen((o) => !o)}
            >
              <ChevronRightIcon
                className={`size-3.5 transition-transform ${open ? "rotate-90" : ""}`}
              />
              {open ? "Hide details" : "Show details"}
            </button>
            {open && (
              <button
                type="button"
                className="inline-flex items-center gap-1 text-xs text-muted-foreground hover:text-foreground"
                onClick={copy}
              >
                {copied ? <CheckIcon className="size-3.5" /> : <CopyIcon className="size-3.5" />}
                {copied ? "Copied" : "Copy"}
              </button>
            )}
          </div>
          {open && (
            <pre className="max-h-48 overflow-auto rounded-md bg-muted p-2 font-mono text-[11px] leading-snug whitespace-pre-wrap break-all text-muted-foreground">
              {raw}
            </pre>
          )}
        </div>
      )}
    </div>
  )
}
