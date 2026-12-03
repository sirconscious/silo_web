import { Suspense } from "react"

import { MonitorPage } from "@/components/monitor/monitor-page"
import { Skeleton } from "@/components/ui/skeleton"

export default function Page() {
  return (
    // useSearchParams (?id=) needs a Suspense boundary with cacheComponents.
    <Suspense fallback={<Skeleton className="h-64 w-full" />}>
      <MonitorPage />
    </Suspense>
  )
}
