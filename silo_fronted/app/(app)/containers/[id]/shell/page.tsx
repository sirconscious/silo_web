import { Suspense } from "react"

import { ShellPage } from "@/components/shell-page"

export default function Page() {
  return (
    // useParams needs a Suspense boundary with cacheComponents.
    <Suspense>
      <ShellPage />
    </Suspense>
  )
}
