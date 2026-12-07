import { BoxesIcon } from "lucide-react"

/** Login and sign-up: a centered card, no sidebar. */
export default function AuthLayout({ children }: LayoutProps<"/">) {
  return (
    <div className="flex min-h-svh flex-col items-center justify-center gap-6 bg-muted p-6">
      <div className="flex items-center gap-2 font-semibold">
        <div className="flex size-8 items-center justify-center rounded-lg bg-primary text-primary-foreground">
          <BoxesIcon className="size-4" />
        </div>
        Silo
      </div>
      <div className="w-full max-w-sm">{children}</div>
    </div>
  )
}
