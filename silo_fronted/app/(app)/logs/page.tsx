import { Suspense } from "react"

import { LogsPage } from "@/components/logs/logs-page"
import { Skeleton } from "@/components/ui/skeleton"

export default function Page() {
  return (
    // useSearchParams (filters and page live in the URL) needs a Suspense
    // boundary with cacheComponents.
    <Suspense fallback={<Skeleton className="h-64 w-full" />}>
      <LogsPage />
    </Suspense>
  )
}
