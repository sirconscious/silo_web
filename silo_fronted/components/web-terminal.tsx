"use client"

import { useEffect, useRef } from "react"
import "@xterm/xterm/css/xterm.css"

import { shellUrl } from "@/lib/api"

export type ShellState = "connecting" | "open" | "closed"

/**
 * An xterm.js terminal connected to a container's shell over a WebSocket.
 * Keys go out as {"type":"input"}, size changes as {"type":"resize"}; the
 * shell's output comes back as binary messages.
 */
export function WebTerminal({
  containerId,
  onState,
  onClose,
}: {
  containerId: string
  onState?: (state: ShellState) => void
  onClose?: (event: CloseEvent, opened: boolean) => void
}) {
  const el = useRef<HTMLDivElement>(null)
  const callbacks = useRef({ onState, onClose })
  useEffect(() => {
    callbacks.current = { onState, onClose }
  }, [onState, onClose])

  useEffect(() => {
    let disposed = false
    let cleanup = () => {}

    ;(async () => {
      // xterm.js needs the DOM, so it's loaded in the browser only.
      const [{ Terminal }, { FitAddon }] = await Promise.all([
        import("@xterm/xterm"),
        import("@xterm/addon-fit"),
      ])
      if (disposed || !el.current) return

      const mono = getComputedStyle(document.documentElement)
        .getPropertyValue("--font-geist-mono")
        .trim()
      const term = new Terminal({
        cursorBlink: true,
        fontSize: 13,
        fontFamily: `${mono ? mono + ", " : ""}ui-monospace, monospace`,
        theme: { background: "#0a0a0a", foreground: "#e5e5e5" },
      })
      const fit = new FitAddon()
      term.loadAddon(fit)
      term.open(el.current)
      fit.fit()

      callbacks.current.onState?.("connecting")
      const ws = new WebSocket(shellUrl(containerId, term.cols, term.rows))
      ws.binaryType = "arraybuffer"
      let opened = false
      const send = (msg: object) => {
        if (ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(msg))
      }

      ws.onopen = () => {
        opened = true
        callbacks.current.onState?.("open")
        term.focus()
      }
      ws.onmessage = (e) => {
        if (e.data instanceof ArrayBuffer) term.write(new Uint8Array(e.data))
      }
      ws.onclose = (e) => {
        callbacks.current.onState?.("closed")
        term.write(`\r\n\x1b[90m[${e.reason || "connection closed"}]\x1b[0m\r\n`)
        callbacks.current.onClose?.(e, opened)
      }

      const data = term.onData((d) => send({ type: "input", data: d }))
      const resize = term.onResize(({ cols, rows }) => send({ type: "resize", cols, rows }))
      const observer = new ResizeObserver(() => {
        try {
          fit.fit()
        } catch {
          // hidden (size 0) while the dialog animates
        }
      })
      observer.observe(el.current)

      cleanup = () => {
        observer.disconnect()
        data.dispose()
        resize.dispose()
        ws.onclose = null
        ws.close()
        term.dispose()
      }
    })()

    return () => {
      disposed = true
      cleanup()
    }
  }, [containerId])

  return <div ref={el} className="h-full w-full" />
}
