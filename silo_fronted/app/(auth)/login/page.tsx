import { Suspense } from "react"

import { AuthForm } from "@/components/auth/auth-form"

export default function LoginPage() {
  return (
    // useSearchParams (?next=) needs a Suspense boundary with cacheComponents.
    <Suspense>
      <AuthForm mode="login" />
    </Suspense>
  )
}
