import { AdminOnly } from "@/components/admin/admin-only"
import { AdminUsersPage } from "@/components/admin/users-page"

export default function Page() {
  return (
    <AdminOnly>
      <AdminUsersPage />
    </AdminOnly>
  )
}
