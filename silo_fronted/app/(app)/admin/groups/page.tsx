import { AdminOnly } from "@/components/admin/admin-only"
import { AdminGroupsPage } from "@/components/admin/groups-page"

export default function Page() {
  return (
    <AdminOnly>
      <AdminGroupsPage />
    </AdminOnly>
  )
}
