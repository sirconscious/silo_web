"use client"

import { useRef, useState } from "react"
import { createPortal } from "react-dom"
import { ExternalLinkIcon, TerminalIcon, XIcon } from "lucide-react"

import { WebTerminal, type ShellState } from "@/components/web-terminal"
import { Button } from "@/components/ui/button"
import type { Container } from "@/lib/api"
import { openShellWindow, toastShellClose } from "@/lib/shell"
import { cn } from "@/lib/utils"

export const shellStateLabel: Record<ShellState, { dot: string; text: string }> = {
  connecting: { dot: "bg-amber-500", text: "Connecting…" },
  open: { dot: "bg-emerald-500", text: "Connected" },
  closed: { dot: "bg-zinc-400", text: "Closed" },
}

/** "Shell" button: opens a floating terminal window inside the running container. */
export function ShellButton({
  container,
  size = "sm",
  onClosed,
}: {
  container: Container
  size?: "sm" | "default"
  onClosed?: () => void
}) {
  const [open, setOpen] = useState(false)
  return (
    <>
      <Button variant="outline" size={size} onClick={() => setOpen(true)}>
        <TerminalIcon /> Shell
      </Button>
      {open &&
        createPortal(
          <ShellWindow
            container={container}
            onDismiss={() => setOpen(false)}
            onClosed={onClosed}
          />,
          document.body,
        )}
    </>
  )
}

/**
 * A terminal in a window you can move (drag the title bar) and resize (drag
 * the bottom-right corner). It isn't modal: the page behind stays usable.
 */
function ShellWindow({
  container,
  onDismiss,
  onClosed,
}: {
  container: Container
  onDismiss: () => void
  onClosed?: () => void
}) {
  const [state, setState] = useState<ShellState>("connecting")
  const [pos, setPos] = useState(() => ({
    x: Math.max(16, (window.innerWidth - 800) / 2),
    y: Math.max(16, (window.innerHeight - 480) / 2),
  }))
  const drag = useRef<{ dx: number; dy: number } | null>(null)

  function onPointerDown(e: React.PointerEvent<HTMLDivElement>) {
    if ((e.target as HTMLElement).closest("button")) return
    drag.current = { dx: e.clientX - pos.x, dy: e.clientY - pos.y }
    e.currentTarget.setPointerCapture(e.pointerId)
  }
  function onPointerMove(e: React.PointerEvent<HTMLDivElement>) {
    if (!drag.current) return
    // Keep the title bar on screen, so the window can always be grabbed again.
    setPos({
      x: Math.min(Math.max(e.clientX - drag.current.dx, -600), window.innerWidth - 120),
      y: Math.min(Math.max(e.clientY - drag.current.dy, 0), window.innerHeight - 40),
    })
  }
  function onPointerUp() {
    drag.current = null
  }

  function popOut() {
    openShellWindow(container.id)
    onDismiss() // one shell per container is enough
  }

  const s = shellStateLabel[state]
  return (
    <div
      role="dialog"
      aria-label={`Shell ${container.hostname}`}
      className="fixed z-50 flex min-h-[200px] min-w-[360px] resize flex-col overflow-hidden rounded-xl bg-[#0a0a0a] shadow-2xl ring-1 ring-foreground/20"
      style={{ left: pos.x, top: pos.y, width: 800, height: 480 }}
    >
      <div
        className="flex h-9 shrink-0 cursor-move items-center gap-2 border-b border-white/10 bg-zinc-900 px-3 text-sm text-zinc-200 select-none"
        onPointerDown={onPointerDown}
        onPointerMove={onPointerMove}
        onPointerUp={onPointerUp}
      >
        <TerminalIcon className="size-4" />
        <span className="font-medium">{container.hostname}</span>
        <span className="flex items-center gap-1.5 text-xs text-zinc-400">
          <span className={cn("size-1.5 rounded-full", s.dot)} />
          {s.text}
        </span>
        <div className="ml-auto flex items-center">
          <Button
            variant="ghost"
            size="icon-sm"
            className="text-zinc-300 hover:bg-white/10 hover:text-white"
            onClick={popOut}
            title="Open in a new window"
            aria-label="Open in a new window"
          >
            <ExternalLinkIcon />
          </Button>
          <Button
            variant="ghost"
            size="icon-sm"
            className="text-zinc-300 hover:bg-white/10 hover:text-white"
            onClick={onDismiss}
            title="Close (ends the shell)"
            aria-label="Close"
          >
            <XIcon />
          </Button>
        </div>
      </div>
      <div className="min-h-0 flex-1 p-2">
        <WebTerminal
          containerId={container.id}
          onState={setState}
          onClose={(e, opened) => {
            onClosed?.()
            toastShellClose(container.hostname, e, opened)
          }}
        />
      </div>
    </div>
  )
}
