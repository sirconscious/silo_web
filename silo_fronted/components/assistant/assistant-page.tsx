"use client"

import { useCallback, useEffect, useRef, useState } from "react"
import Markdown from "react-markdown"
import remarkGfm from "remark-gfm"
import {
  AlertTriangleIcon,
  BotIcon,
  CheckIcon,
  ChevronRightIcon,
  LoaderCircleIcon,
  RotateCcwIcon,
  SendIcon,
  ShieldAlertIcon,
  SquarePenIcon,
  WrenchIcon,
  XIcon,
} from "lucide-react"

import { useSession } from "@/components/session-provider"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { Textarea } from "@/components/ui/textarea"
import {
  agentApi,
  conversationId,
  toolLabels,
  type AgentEvent,
  type AgentSession,
  type ChatItem,
  type Confirmation,
} from "@/lib/agent"
import { ApiError } from "@/lib/api"
import { cn } from "@/lib/utils"

const SUGGESTIONS = [
  "What's running right now?",
  "Which container uses the most memory?",
  "Show the latest events in the logs",
  "Create a container named web with 128M of memory",
]

/** The Assistant page: chat with the agent about the current group's containers. */
export function AssistantPage() {
  const { groupId, group, scope, isAdmin } = useSession()
  // Site admins also get the "All groups" view, like the rest of the UI.
  if (scope === "all" && isAdmin) return <Chat key="all" groupId={undefined} />
  if (groupId === undefined || !group) {
    return (
      <Notice title="Pick a group">
        The assistant works inside a group. Create or join one, or choose it in the switcher at the top of the
        sidebar.
      </Notice>
    )
  }
  return <Chat key={groupId} groupId={groupId} />
}

/** groupId undefined: every group (site admins). */
function Chat({ groupId }: { groupId: number | undefined }) {
  const [session, setSession] = useState<AgentSession | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [conversation, setConversation] = useState<string | null>(null)
  const [items, setItems] = useState<ChatItem[]>([])
  const [pending, setPending] = useState<Confirmation | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [input, setInput] = useState("")
  const bottom = useRef<HTMLDivElement>(null)

  const load = useCallback(async () => {
    setLoadError(null)
    try {
      const conv = conversationId(groupId)
      const [s, h] = await Promise.all([agentApi.session(groupId), agentApi.history(groupId, conv)])
      setSession(s)
      setConversation(conv)
      setItems(h.messages)
      setPending(h.pending[0] ?? null)
    } catch (e) {
      setLoadError(describe(e))
    }
  }, [groupId])

  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect -- loading data on mount
    void load()
  }, [load])

  useEffect(() => {
    bottom.current?.scrollIntoView({ behavior: "smooth", block: "end" })
  }, [items, pending, busy])

  const onEvent = useCallback((e: AgentEvent) => {
    switch (e.type) {
      case "token":
        setItems((xs) => {
          const last = xs[xs.length - 1]
          if (last?.role === "assistant") return [...xs.slice(0, -1), { ...last, text: last.text + e.text }]
          return [...xs, { role: "assistant", text: e.text }]
        })
        break
      case "tool_call":
        setItems((xs) => [...xs, { role: "tool", id: e.id, name: e.name, args: e.args, result: null, status: "pending" }])
        break
      case "tool_result":
        setItems((xs) => {
          const known = xs.some((x) => x.role === "tool" && x.id === e.id)
          if (!known) {
            // A resumed call: its card came from the history.
            return [...xs, { role: "tool", id: e.id, name: e.name, args: {}, result: e.result, status: e.status }]
          }
          return xs.map((x) => (x.role === "tool" && x.id === e.id ? { ...x, result: e.result, status: e.status } : x))
        })
        break
      case "confirm":
        setPending({ id: e.id, action: e.action, summary: e.summary, details: e.details })
        break
      case "error":
        setError(e.message)
        break
    }
  }, [])

  async function run(body: { message: string } | { resume: { id: string; approved: boolean } }) {
    if (!conversation) return
    setBusy(true)
    setError(null)
    try {
      await agentApi.chat({ groupId: groupId ?? null, conversation, ...body }, onEvent)
    } catch (e) {
      setError(describe(e))
    } finally {
      setBusy(false)
    }
  }

  function send(text: string) {
    const message = text.trim()
    if (!message || busy || pending) return
    setInput("")
    setItems((xs) => [...xs, { role: "user", text: message }])
    void run({ message })
  }

  function answer(approved: boolean) {
    if (!pending) return
    const id = pending.id
    setPending(null)
    void run({ resume: { id, approved } })
  }

  async function newConversation() {
    if (busy || !conversation) return
    try {
      await agentApi.forget(groupId, conversation)
    } catch {
      // the old conversation stays in the database; a new one starts anyway
    }
    setConversation(conversationId(groupId, true))
    setItems([])
    setPending(null)
    setError(null)
  }

  if (loadError) {
    return (
      <Notice title="The assistant isn't available" action={<Button variant="outline" onClick={load}><RotateCcwIcon /> Retry</Button>}>
        {loadError}
      </Notice>
    )
  }
  if (!session) {
    return (
      <div className="flex items-center gap-2 text-sm text-muted-foreground">
        <LoaderCircleIcon className="size-4 animate-spin" /> Loading the assistant…
      </div>
    )
  }

  const blocked = busy || pending !== null || !session.model.ok

  return (
    <div className="flex h-[calc(100svh-8rem)] flex-col gap-4">
      <div className="flex flex-wrap items-center gap-2">
        <BotIcon className="size-5" />
        <h1 className="text-xl font-semibold">Assistant</h1>
        <Badge variant="outline">{session.group.name}</Badge>
        {session.readOnly && <Badge variant="secondary">read-only</Badge>}
        {session.siteRole === "admin" && <Badge variant="secondary">site admin</Badge>}
        <span className="text-xs text-muted-foreground">{session.model.model}</span>
        <Button variant="outline" size="sm" className="ml-auto" onClick={newConversation} disabled={busy}>
          <SquarePenIcon /> New conversation
        </Button>
      </div>

      {!session.model.ok && (
        <div className="flex items-start gap-2 rounded-lg border border-destructive/30 bg-destructive/10 p-3 text-sm text-destructive">
          <AlertTriangleIcon className="mt-0.5 size-4 shrink-0" />
          <span>The model isn&apos;t usable: {session.model.error}</span>
        </div>
      )}

      <Card className="min-h-0 flex-1">
        <CardContent className="h-full overflow-y-auto">
          {items.length === 0 && !busy ? (
            <Empty session={session} onPick={send} disabled={blocked} />
          ) : (
            <div className="flex flex-col gap-3 pb-2">
              {items.map((item, i) => (
                <Item key={item.role === "tool" ? item.id : i} item={item} />
              ))}
              {pending && <ConfirmCard confirmation={pending} onAnswer={answer} />}
              {busy && !pending && (
                <div className="flex items-center gap-2 text-sm text-muted-foreground">
                  <LoaderCircleIcon className="size-4 animate-spin" /> Working…
                </div>
              )}
              {error && (
                <div className="flex items-start gap-2 rounded-lg border border-destructive/30 bg-destructive/10 p-3 text-sm text-destructive">
                  <AlertTriangleIcon className="mt-0.5 size-4 shrink-0" />
                  <span>{error}</span>
                </div>
              )}
              <div ref={bottom} />
            </div>
          )}
        </CardContent>
      </Card>

      <form
        className="flex items-end gap-2"
        onSubmit={(e) => {
          e.preventDefault()
          send(input)
        }}
      >
        <Textarea
          value={input}
          onChange={(e) => setInput(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Enter" && !e.shiftKey && !e.nativeEvent.isComposing) {
              e.preventDefault()
              send(input)
            }
          }}
          placeholder={
            pending
              ? "Approve or reject the action above first"
              : session.readOnly
                ? "Ask about the containers, their usage or the logs…"
                : "Ask or tell the assistant what to do… (Shift+Enter for a new line)"
          }
          maxLength={4000}
          rows={2}
          className="min-h-14 resize-none bg-background"
          disabled={!session.model.ok}
        />
        <Button type="submit" size="icon-lg" disabled={blocked || !input.trim()} aria-label="Send">
          {busy ? <LoaderCircleIcon className="animate-spin" /> : <SendIcon />}
        </Button>
      </form>
    </div>
  )
}

function Empty({ session, onPick, disabled }: { session: AgentSession; onPick: (s: string) => void; disabled: boolean }) {
  const suggestions = session.readOnly ? SUGGESTIONS.slice(0, 3) : SUGGESTIONS
  return (
    <div className="flex h-full flex-col items-center justify-center gap-4 py-10 text-center">
      <BotIcon className="size-10 text-muted-foreground" />
      <div className="max-w-md space-y-1">
        <p className="font-medium">Manage {session.group.name} in plain words</p>
        <p className="text-sm text-muted-foreground">
          The assistant acts with your login and your role{session.readOnly ? " (read-only here)" : ""}. Stopping,
          deleting, lowering limits, removing packages and member changes always ask you first.
        </p>
      </div>
      <div className="flex max-w-xl flex-wrap justify-center gap-2">
        {suggestions.map((s) => (
          <Button key={s} variant="outline" size="sm" disabled={disabled} onClick={() => onPick(s)}>
            {s}
          </Button>
        ))}
      </div>
    </div>
  )
}

function Item({ item }: { item: ChatItem }) {
  if (item.role === "user") {
    return (
      <div className="ml-auto max-w-[80%] rounded-2xl rounded-br-sm bg-primary px-4 py-2 text-sm whitespace-pre-wrap text-primary-foreground">
        {item.text}
      </div>
    )
  }
  if (item.role === "assistant") {
    return (
      <div className="max-w-[90%] text-sm leading-relaxed">
        <Markdown remarkPlugins={[remarkGfm]} components={markdown}>
          {item.text}
        </Markdown>
      </div>
    )
  }
  return <ToolStep item={item} />
}

function ToolStep({ item }: { item: Extract<ChatItem, { role: "tool" }> }) {
  const args = Object.entries(item.args ?? {}).filter(([, v]) => v !== null && v !== undefined && v !== "")
  return (
    <details className="group max-w-[90%] rounded-lg border bg-muted/40 text-xs">
      <summary className="flex cursor-pointer list-none items-center gap-2 px-3 py-1.5 select-none">
        <ChevronRightIcon className="size-3.5 transition-transform group-open:rotate-90" />
        {item.status === "pending" ? (
          <LoaderCircleIcon className="size-3.5 animate-spin text-muted-foreground" />
        ) : item.status === "error" ? (
          <XIcon className="size-3.5 text-destructive" />
        ) : (
          <WrenchIcon className="size-3.5 text-muted-foreground" />
        )}
        <span className="font-medium">{toolLabels[item.name] ?? item.name}</span>
        {args.length > 0 && (
          <span className="truncate text-muted-foreground">
            {args.map(([k, v]) => `${k}: ${typeof v === "string" ? v : JSON.stringify(v)}`).join(", ")}
          </span>
        )}
      </summary>
      <div className="border-t px-3 py-2">
        <pre className="max-h-64 overflow-auto font-mono text-[11px] whitespace-pre-wrap text-muted-foreground">
          {item.result === null ? "waiting…" : prettify(item.result)}
        </pre>
      </div>
    </details>
  )
}

function ConfirmCard({ confirmation, onAnswer }: { confirmation: Confirmation; onAnswer: (approved: boolean) => void }) {
  return (
    <Card size="sm" className="max-w-xl border-amber-500/40 bg-amber-500/5">
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <ShieldAlertIcon className="size-4 text-amber-600" /> Confirm: {toolLabels[confirmation.action] ?? confirmation.action}
        </CardTitle>
        <CardDescription>{confirmation.summary}</CardDescription>
      </CardHeader>
      <CardContent className="flex gap-2">
        <Button
          variant={/delete|kick|block|leave/.test(confirmation.action) ? "destructive" : "default"}
          onClick={() => onAnswer(true)}
        >
          <CheckIcon /> Approve
        </Button>
        <Button variant="outline" onClick={() => onAnswer(false)}>
          <XIcon /> Reject
        </Button>
      </CardContent>
    </Card>
  )
}

function Notice({ title, children, action }: { title: string; children: React.ReactNode; action?: React.ReactNode }) {
  return (
    <Card className="mx-auto max-w-lg">
      <CardHeader>
        <CardTitle>{title}</CardTitle>
        <CardDescription>{children}</CardDescription>
      </CardHeader>
      {action && <CardContent>{action}</CardContent>}
    </Card>
  )
}

function describe(e: unknown): string {
  if (e instanceof ApiError) return e.detail ? `${e.title}: ${e.detail}` : e.title
  return e instanceof Error ? e.message : String(e)
}

function prettify(result: string): string {
  try {
    return JSON.stringify(JSON.parse(result), null, 2)
  } catch {
    return result
  }
}

// Markdown without a typography plugin: small, explicit styles.
const markdown: React.ComponentProps<typeof Markdown>["components"] = {
  p: ({ children }) => <p className="my-1.5">{children}</p>,
  ul: ({ children }) => <ul className="my-1.5 list-disc space-y-0.5 pl-5">{children}</ul>,
  ol: ({ children }) => <ol className="my-1.5 list-decimal space-y-0.5 pl-5">{children}</ol>,
  a: ({ href, children }) => (
    <a href={href} target="_blank" rel="noreferrer" className="font-medium text-primary underline underline-offset-4">
      {children}
    </a>
  ),
  code: ({ children, className }) => (
    <code className={cn("rounded bg-muted px-1 py-0.5 font-mono text-[0.85em]", className)}>{children}</code>
  ),
  pre: ({ children }) => <pre className="my-2 overflow-x-auto rounded-lg bg-muted p-3 [&_code]:bg-transparent [&_code]:p-0">{children}</pre>,
  table: ({ children }) => (
    <div className="my-2 overflow-x-auto">
      <table className="w-full border-collapse text-xs">{children}</table>
    </div>
  ),
  th: ({ children }) => <th className="border-b px-2 py-1 text-left font-medium">{children}</th>,
  td: ({ children }) => <td className="border-b px-2 py-1">{children}</td>,
  h1: ({ children }) => <h3 className="mt-3 mb-1 font-semibold">{children}</h3>,
  h2: ({ children }) => <h3 className="mt-3 mb-1 font-semibold">{children}</h3>,
  h3: ({ children }) => <h3 className="mt-3 mb-1 font-semibold">{children}</h3>,
}
