"use client"

import { useCallback, useEffect, useRef, useState } from "react"

/**
 * Loads data now and then every `intervalMs`, while the tab is visible.
 * `reload()` fetches again right away (after an action).
 */
export function usePoll<T>(load: () => Promise<T>, intervalMs = 3000) {
  const [data, setData] = useState<T | undefined>(undefined)
  const [error, setError] = useState<unknown>(undefined)
  const [loading, setLoading] = useState(true)
  const loadRef = useRef(load)
  useEffect(() => {
    loadRef.current = load
  }, [load])

  const reload = useCallback(async () => {
    try {
      const next = await loadRef.current()
      setData(next)
      setError(undefined)
    } catch (err) {
      setError(err)
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    reload()
    const timer = setInterval(() => {
      if (document.visibilityState === "visible") reload()
    }, intervalMs)
    return () => clearInterval(timer)
  }, [reload, intervalMs])

  return { data, error, loading, reload }
}
