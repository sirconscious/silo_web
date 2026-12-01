import { Suspense } from "react"

import { ContainerDetails } from "@/components/container-details"
import { Skeleton } from "@/components/ui/skeleton"

export default function ContainerPage() {
  return (
    // useParams needs a Suspense boundary with cacheComponents (the id is only known at request time).
    <Suspense fallback={<Skeleton className="h-48 w-full" />}>
      <ContainerDetails />
    </Suspense>
  )
}
