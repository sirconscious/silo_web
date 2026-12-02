"use client"

import { useEffect, useState } from "react"
import { useParams } from "next/navigation"
import { RotateCcwIcon, TerminalIcon } from "lucide-react"

import { shellStateLabel } from "@/components/shell-window"
import { WebTerminal, type ShellState } from "@/components/web-terminal"
import { Button } from "@/components/ui/button"
import { api } from "@/lib/api"
import { toastShellClose } from "@/lib/shell"
import { cn } from "@/lib/utils"

/** The shell alone, filling its own browser window (opened with "Open in a new window"). */
export function ShellPage() {
  const { id } = useParams<{ id: string }>()
  const [hostname, setHostname] = useState(id)
  const [state, setState] = useState<ShellState>("connecting")
  const [session, setSession] = useState(0) // bump to reconnect

  useEffect(() => {
    api
      .get(id)
      .then((c) => setHostname(c.hostname))
      .catch(() => {})
  }, [id])

  useEffect(() => {
    document.title = `${hostname} · shell`
  }, [hostname])

  const s = shellStateLabel[state]
  return (
    // Covers the app's header: this window is only the terminal.
    <div className="fixed inset-0 z-50 flex flex-col bg-[#0a0a0a]">
      <div className="flex h-9 shrink-0 items-center gap-2 border-b border-white/10 bg-zinc-900 px-3 text-sm text-zinc-200">
        <TerminalIcon className="size-4" />
        <span className="font-medium">{hostname}</span>
        <span className="flex items-center gap-1.5 text-xs text-zinc-400">
          <span className={cn("size-1.5 rounded-full", s.dot)} />
          {s.text}
        </span>
        {state === "closed" && (
          <Button
            variant="ghost"
            size="sm"
            className="ml-auto text-zinc-300 hover:bg-white/10 hover:text-white"
            onClick={() => setSession((n) => n + 1)}
          >
            <RotateCcwIcon /> Reconnect
          </Button>
        )}
      </div>
      <div className="min-h-0 flex-1 p-2">
        <WebTerminal
          key={session}
          containerId={id}
          onState={setState}
          onClose={(e, opened) => toastShellClose(hostname, e, opened)}
        />
      </div>
    </div>
  )
}
