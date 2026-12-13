// Memory limits as the engine reads them: a number with an optional K, M or G
// suffix (powers of 1024), or "max". A number without a unit is bytes, which
// is why "20" can't start anything: the API refuses less than 4M.

const UNITS: Record<string, number> = { "": 1, K: 1024, M: 1024 ** 2, G: 1024 ** 3 }

/** Bytes of a memory value, Infinity for "max", null if it isn't valid. */
export function memoryBytes(value: string): number | null {
  if (value === "max") return Infinity
  const m = /^([1-9][0-9]*)([KMG]?)$/.exec(value)
  return m ? Number(m[1]) * UNITS[m[2]] : null
}

/** The least the API accepts (Quotas.MinMemoryBytes): starting a container takes 2 to 3 MB. */
export const MIN_MEMORY = 4 * 1024 ** 2
/** Below this, a container starts but apk, nginx and the like may be killed. */
export const LOW_MEMORY = 32 * 1024 ** 2

export interface MemoryWarning {
  /** "error": the API will refuse it. "warning": allowed, but probably too little. */
  level: "error" | "warning"
  text: string
}

/** What to tell the user about a memory value as they type it, or null if it is fine. */
export function memoryWarning(raw: string): MemoryWarning | null {
  const value = raw.trim()
  if (value === "") return null
  const bytes = memoryBytes(value)
  if (bytes === null) {
    return { level: "error", text: "Use a number with K, M or G (for example 256M or 1G), or max." }
  }
  if (/^[0-9]+$/.test(value) && bytes < MIN_MEMORY) {
    return {
      level: "error",
      text: `A number without a unit is bytes: ${value} is ${value} bytes. Did you mean ${value}M?`,
    }
  }
  if (bytes < MIN_MEMORY) {
    return { level: "error", text: "Too little to start a container: use at least 4M." }
  }
  if (bytes < LOW_MEMORY) {
    return {
      level: "warning",
      text: "Low: the container starts, but programs like apk or nginx may be killed for lack of memory. 64M or more is safer.",
    }
  }
  return null
}
