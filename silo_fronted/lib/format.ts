const rtf = new Intl.RelativeTimeFormat("en", { numeric: "auto" })

/** "3 minutes ago" style. The API sends UTC timestamps. */
export function formatRelative(iso: string | null | undefined): string {
  if (!iso) return "—"
  const date = parseUtc(iso)
  const seconds = Math.round((date.getTime() - Date.now()) / 1000)
  const abs = Math.abs(seconds)
  if (abs < 60) return rtf.format(seconds, "second")
  if (abs < 3600) return rtf.format(Math.round(seconds / 60), "minute")
  if (abs < 86400) return rtf.format(Math.round(seconds / 3600), "hour")
  return rtf.format(Math.round(seconds / 86400), "day")
}

export function formatDateTime(iso: string | null | undefined): string {
  if (!iso) return "—"
  return parseUtc(iso).toLocaleString()
}

// Timestamps without a zone (from a `timestamp` column) are UTC.
function parseUtc(iso: string): Date {
  return new Date(/[zZ]|[+-]\d\d:?\d\d$/.test(iso) ? iso : `${iso}Z`)
}
