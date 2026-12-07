import { Suspense } from "react"

import { InviteLinkPage } from "@/components/invite-link-page"
import { Skeleton } from "@/components/ui/skeleton"

/** Where the invitation emails link to. Needs a login (the proxy sends to /login first). */
export default function Page() {
  return (
    <Suspense fallback={<Skeleton className="h-40 w-full" />}>
      <InviteLinkPage />
    </Suspense>
  )
}
