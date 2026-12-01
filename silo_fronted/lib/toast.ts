import { toast } from "sonner"
import { ApiError } from "@/lib/api"

const hints: Record<number, string> = {
  503: "The API isn't running as root. Start it with sudo.",
}

/** Shows an API error as a toast: the problem title, then its detail. */
export function toastError(action: string, err: unknown) {
  if (err instanceof ApiError) {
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
