// Voice for the Assistant page. The browser only records and plays sound:
// transcription and speech are done by the agent (../silo_Agent), so the
// OpenAI key never reaches the browser.

import { agentFetch } from "@/lib/agent"

/** Longest recording; it stops by itself after this. */
export const MAX_RECORDING_SECONDS = 90

// MediaRecorder formats, best first: Chrome/Edge/Firefox record Opus in WebM or Ogg, Safari MP4.
const RECORDING_TYPES = ["audio/webm;codecs=opus", "audio/webm", "audio/ogg;codecs=opus", "audio/mp4"]

export function voiceSupported(): boolean {
  return (
    typeof window !== "undefined" &&
    typeof MediaRecorder !== "undefined" &&
    !!navigator.mediaDevices?.getUserMedia &&
    typeof AudioContext !== "undefined"
  )
}

/** Why the microphone can't be used, in plain words. */
export function micErrorMessage(e: unknown): string {
  if (typeof window !== "undefined" && !window.isSecureContext) {
    return "The microphone only works on https or on localhost. Open the web UI at http://localhost:3000."
  }
  const name = e instanceof DOMException ? e.name : ""
  if (name === "NotAllowedError" || name === "SecurityError")
    return "Microphone access was refused. Allow it for this site in the browser (the icon next to the address), then try again."
  if (name === "NotFoundError" || name === "OverconstrainedError") return "No microphone was found."
  if (name === "NotReadableError") return "The microphone is busy or unavailable (another app may be using it)."
  return e instanceof Error ? e.message : String(e)
}

/** One recording: start() asks for the microphone, stop() gives the audio. */
export class Recorder {
  private chunks: Blob[] = []
  private constructor(
    private stream: MediaStream,
    private rec: MediaRecorder,
  ) {
    rec.ondataavailable = (e) => {
      if (e.data.size > 0) this.chunks.push(e.data)
    }
  }

  static async start(): Promise<Recorder> {
    if (!voiceSupported()) throw new Error(micErrorMessage(null))
    const stream = await navigator.mediaDevices.getUserMedia({
      audio: {
        echoCancellation: true,
        noiseSuppression: true,
        autoGainControl: true,
      },
    })
    const mimeType = RECORDING_TYPES.find((t) => MediaRecorder.isTypeSupported(t))
    const rec = new MediaRecorder(stream, mimeType ? { mimeType } : undefined)
    const r = new Recorder(stream, rec)
    rec.start(250)
    return r
  }

  stop(): Promise<Blob> {
    return new Promise((resolve) => {
      this.rec.onstop = () => {
        this.release()
        resolve(new Blob(this.chunks, { type: this.rec.mimeType || "audio/webm" }))
      }
      if (this.rec.state === "inactive") this.rec.onstop(new Event("stop"))
      else this.rec.stop()
    })
  }

  cancel() {
    this.rec.onstop = null
    if (this.rec.state !== "inactive") this.rec.stop()
    this.release()
  }

  private release() {
    for (const t of this.stream.getTracks()) t.stop()
  }
}

export interface Transcript {
  text: string
  /** Detected language codes (ISO 639-1 like "fr", "ar"); empty when the model isn't sure. */
  languages: string[]
}

export async function transcribe(audio: Blob): Promise<Transcript> {
  const res = await agentFetch("/api/agent/voice/transcribe", {
    method: "POST",
    body: audio,
    headers: { "Content-Type": audio.type || "audio/webm" },
  })
  return res.json()
}

/**
 * Plays replies read aloud by the agent. The audio is streamed (16-bit mono
 * PCM) and each piece is scheduled right after the previous one, so it starts
 * playing about a second after the request.
 */
export class Speaker {
  private ctx: AudioContext | null = null
  private abort: AbortController | null = null
  private sources = new Set<AudioBufferSourceNode>()
  constructor(private onChange: (speaking: boolean) => void) {}

  /** Call from a click: browsers only allow sound after the user did something on the page. */
  unlock() {
    if (!this.ctx) this.ctx = new AudioContext()
    if (this.ctx.state === "suspended") void this.ctx.resume()
  }

  /** Reads `text` aloud. Resolves when the audio has been received (it may still be playing). */
  async speak(text: string): Promise<void> {
    this.stop()
    this.unlock()
    const ctx = this.ctx!
    const abort = new AbortController()
    this.abort = abort
    this.onChange(true)
    let received = false
    const finishIfDone = () => {
      if (this.abort === abort && received && this.sources.size === 0) {
        this.abort = null
        this.onChange(false)
      }
    }
    try {
      const res = await agentFetch("/api/agent/voice/speak", {
        method: "POST",
        body: JSON.stringify({ text }),
        signal: abort.signal,
      })
      const rate = Number(/rate=(\d+)/.exec(res.headers.get("X-Audio-Format") ?? "")?.[1] ?? 24000)
      const reader = res.body!.getReader()
      // A little lead so the first pieces don't run dry while the next ones arrive.
      let at = ctx.currentTime + 0.15
      let carry: Uint8Array | null = null
      for (;;) {
        const { value, done } = await reader.read()
        if (done) break
        let bytes = value
        if (carry) {
          const joined = new Uint8Array(carry.length + bytes.length)
          joined.set(carry)
          joined.set(bytes, carry.length)
          bytes = joined
          carry = null
        }
        const even = bytes.length - (bytes.length % 2)
        if (even < bytes.length) carry = bytes.slice(even)
        const samples = even / 2
        if (samples === 0) continue
        const view = new DataView(bytes.buffer, bytes.byteOffset, even)
        const buffer = ctx.createBuffer(1, samples, rate)
        const channel = buffer.getChannelData(0)
        for (let i = 0; i < samples; i++) channel[i] = view.getInt16(i * 2, true) / 32768
        const src = ctx.createBufferSource()
        src.buffer = buffer
        src.connect(ctx.destination)
        at = Math.max(at, ctx.currentTime + 0.02)
        src.start(at)
        at += buffer.duration
        this.sources.add(src)
        src.onended = () => {
          this.sources.delete(src)
          finishIfDone()
        }
      }
      received = true
      finishIfDone()
    } catch (e) {
      if (abort.signal.aborted) return
      if (this.abort === abort) {
        this.abort = null
        this.stopSources()
        this.onChange(false)
      }
      throw e
    }
  }

  /** Stops what is playing and what is still coming. */
  stop() {
    const wasActive = this.abort !== null || this.sources.size > 0
    this.abort?.abort()
    this.abort = null
    this.stopSources()
    if (wasActive) this.onChange(false)
  }

  close() {
    this.stop()
    void this.ctx?.close()
    this.ctx = null
  }

  private stopSources() {
    for (const s of this.sources) {
      s.onended = null
      try {
        s.stop()
      } catch {
        // not started yet
      }
    }
    this.sources.clear()
  }
}
