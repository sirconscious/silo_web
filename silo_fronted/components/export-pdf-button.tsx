"use client"

import { useState } from "react"
import { FileDownIcon, Loader2Icon } from "lucide-react"
import { toast } from "sonner"

import { Button } from "@/components/ui/button"
import { downloadReport } from "@/lib/api"
import { toastError } from "@/lib/toast"

/**
 * Downloads the PDF report: every container, or only `containerId`. The API
 * samples usage for a second and lists packages, so it takes a moment.
 */
export function ExportPdfButton({
  containerId,
  variant = "outline",
}: {
  containerId?: string
  variant?: "outline" | "default" | "ghost"
}) {
  const [busy, setBusy] = useState(false)

  async function exportPdf() {
    setBusy(true)
    try {
      const { blob, filename } = await downloadReport(containerId)
      const url = URL.createObjectURL(blob)
      const a = document.createElement("a")
      a.href = url
      a.download = filename
      a.click()
      setTimeout(() => URL.revokeObjectURL(url), 10_000)
      toast.success(`Report downloaded: ${filename}`)
    } catch (err) {
      toastError("Export PDF", err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Button variant={variant} onClick={exportPdf} disabled={busy}>
      {busy ? <Loader2Icon className="animate-spin" /> : <FileDownIcon />}
      {busy ? "Building PDF…" : "Export PDF"}
    </Button>
  )
}
