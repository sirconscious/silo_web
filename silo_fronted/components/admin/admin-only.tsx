"use client"

import { useSession } from "@/components/session-provider"
import { Card, CardContent } from "@/components/ui/card"

/** Hides admin pages from other users (the API refuses them anyway: 403). */
export function AdminOnly({ children }: { children: React.ReactNode }) {
  const { isAdmin } = useSession()
  if (!isAdmin) {
    return (
      <Card>
        <CardContent className="py-10 text-center text-sm text-muted-foreground">
          Only site administrators can see this page.
        </CardContent>
      </Card>
    )
  }
  return children
}
