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

const units = ["B", "KiB", "MiB", "GiB", "TiB"]

/** 1536 -> "1.5 KiB" */
export function formatBytes(bytes: number | null | undefined, digits = 1): string {
  if (bytes == null) return "—"
  let v = bytes
  let i = 0
  while (v >= 1024 && i < units.length - 1) {
    v /= 1024
    i++
  }
  return `${i === 0 ? v : v.toFixed(digits)} ${units[i]}`
}

/** Bytes per second -> "12.3 KiB/s" */
export function formatRate(bytesPerSec: number): string {
  return `${formatBytes(bytesPerSec)}/s`
}
