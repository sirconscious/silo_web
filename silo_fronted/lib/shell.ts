import { toast } from "sonner"

/** Opens a container's shell in its own browser window (one per container). */
export function openShellWindow(id: string) {
  window.open(`/containers/${id}/shell`, `silo-shell-${id}`, "popup,width=960,height=600")
}

/** Toast for a shell that ended badly. A normal "exit" (code 1000) shows nothing. */
export function toastShellClose(hostname: string, e: CloseEvent, opened: boolean) {
  if (!opened) {
    // The handshake failed: the browser gives no details (403, 404, 503 or API down).
    toast.error(`Shell to ${hostname} failed`, {
      description:
        "Couldn't connect. Check that the API runs as root and that this page's address is in Cors:Origins.",
    })
  } else if (e.code !== 1000) {
    toast.error(`Shell to ${hostname} failed`, {
      description: e.reason || `Connection lost (code ${e.code}).`,
    })
  }
}
