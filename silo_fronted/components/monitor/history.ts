"use client"

import { useEffect, useRef, useState } from "react"

import type { StatsSnapshot } from "@/lib/api"

/** How many samples are kept per container (one per second). */
export const HISTORY = 60

export interface Point {
  t: number // seconds since the page opened
  cpu: number
  memory: number
  anon: number
  file: number
  rx: number
  tx: number
  pids: number
}

/**
 * Turns the stream of snapshots into the last 60 points per container, for
 * the charts. The API only gives the current values; the history lives here.
 */
export function useHistory(snapshot: StatsSnapshot | undefined) {
  const [history, setHistory] = useState<Record<string, Point[]>>({})
  const [hostCpu, setHostCpu] = useState<{ t: number; cpu: number }[]>([])
  const start = useRef<number | null>(null)
  const lastTime = useRef<string | null>(null)

  useEffect(() => {
    if (!snapshot || snapshot.time === lastTime.current) return
    lastTime.current = snapshot.time
    const now = Date.parse(snapshot.time) / 1000
    start.current ??= now
    const t = Math.round(now - start.current)

    setHostCpu((h) => [...h, { t, cpu: snapshot.host.cpuPercent }].slice(-HISTORY))
    setHistory((prev) => {
      const next: Record<string, Point[]> = {}
      for (const c of snapshot.containers) {
        const point: Point = {
          t,
          cpu: c.cpuPercent,
          memory: c.memoryBytes,
          anon: c.memoryAnonBytes,
          file: c.memoryFileBytes,
          rx: c.netRxBytesPerSec,
          tx: c.netTxBytesPerSec,
          pids: c.pids,
        }
        next[c.id] = [...(prev[c.id] ?? []), point].slice(-HISTORY)
      }
      return next // deleted containers drop out
    })
  }, [snapshot])

  return { history, hostCpu }
}
