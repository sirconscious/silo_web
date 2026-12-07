import { Suspense } from "react"

import { GroupPage } from "@/components/groups/group-page"
import { Skeleton } from "@/components/ui/skeleton"

export default function Page() {
  return (
    // useParams needs a Suspense boundary with cacheComponents.
    <Suspense fallback={<Skeleton className="h-64 w-full" />}>
      <GroupPage />
    </Suspense>
  )
}
