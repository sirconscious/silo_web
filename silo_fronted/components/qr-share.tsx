"use client"

import { useState } from "react"
import { CheckIcon, CopyIcon, DownloadIcon } from "lucide-react"
import { toast } from "sonner"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"

/** Copies text to the clipboard, with a toast. */
export async function copyText(text: string, what = "Copied") {
  try {
    await navigator.clipboard.writeText(text)
    toast.success(what)
    return true
  } catch {
    toast.error("Couldn't copy: select the text and copy it by hand")
    return false
  }
}

/**
 * A QR code (PNG from the API) with its link: copy the link, or download the
 * image to send it another way.
 */
export function QrShare({ qrPng, link, fileName }: { qrPng: string; link: string; fileName: string }) {
  const [copied, setCopied] = useState(false)
  return (
    <div className="grid gap-3">
      <div className="mx-auto rounded-lg border bg-white p-2">
        {/* eslint-disable-next-line @next/next/no-img-element -- a data: URI, nothing to optimize */}
        <img src={qrPng} alt="QR code of the invitation link" width={208} height={208} className="size-52" />
      </div>
      <div className="flex gap-2">
        <Input value={link} readOnly className="font-mono text-xs" onFocus={(e) => e.currentTarget.select()} aria-label="Invitation link" />
        <Button
          type="button"
          variant="outline"
          onClick={async () => {
            if (await copyText(link, "Link copied")) {
              setCopied(true)
              setTimeout(() => setCopied(false), 2000)
            }
          }}
        >
          {copied ? <CheckIcon /> : <CopyIcon />} Copy
        </Button>
      </div>
      <Button type="button" variant="outline" nativeButton={false} render={<a href={qrPng} download={fileName} />}>
        <DownloadIcon /> Download QR code
      </Button>
    </div>
  )
}
