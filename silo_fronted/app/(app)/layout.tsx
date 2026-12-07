import { Suspense } from "react"

import { AppShell } from "@/components/app-shell"
import { Skeleton } from "@/components/ui/skeleton"

/** Every page that needs a login: sidebar, group switcher, top bar. */
export default function AppLayout({ children }: LayoutProps<"/">) {
  return (
    // The session is read in the browser (usePathname, the login cookie), so
    // it needs a Suspense boundary with cacheComponents.
    <Suspense fallback={<Loading />}>
      <AppShell fallback={<Loading />}>{children}</AppShell>
    </Suspense>
  )
}

function Loading() {
  return (
    <div className="mx-auto grid w-full max-w-6xl gap-4 px-4 py-8">
      <Skeleton className="h-8 w-48" />
      <Skeleton className="h-64 w-full" />
    </div>
  )
}
