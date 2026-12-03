import type { Metadata } from "next"
import Link from "next/link"
import { Geist, Geist_Mono } from "next/font/google"
import { BoxesIcon } from "lucide-react"

import { ApiStatus } from "@/components/api-status"
import { Toaster } from "@/components/ui/sonner"
import { TooltipProvider } from "@/components/ui/tooltip"
import "./globals.css"

const geistSans = Geist({
  variable: "--font-sans",
  subsets: ["latin"],
})

const geistMono = Geist_Mono({
  variable: "--font-geist-mono",
  subsets: ["latin"],
})

export const metadata: Metadata = {
  title: "Silo",
  description: "Web interface for the Silo container engine",
}

export default function RootLayout({ children }: LayoutProps<"/">) {
  return (
    <html lang="en" className={`${geistSans.variable} ${geistMono.variable} h-full antialiased`}>
      <body className="flex min-h-full flex-col bg-muted">
        <TooltipProvider>
          <header className="border-b bg-background">
            <div className="mx-auto flex h-14 max-w-6xl items-center justify-between px-4">
              <div className="flex items-center gap-6">
                <Link href="/" className="flex items-center gap-2 font-semibold">
                  <BoxesIcon className="size-5" /> Silo
                </Link>
                <nav className="flex gap-4 text-sm text-muted-foreground">
                  <Link href="/" className="hover:text-foreground">
                    Containers
                  </Link>
                  <Link href="/monitor" className="hover:text-foreground">
                    Monitor
                  </Link>
                </nav>
              </div>
              <ApiStatus />
            </div>
          </header>
          <main className="mx-auto w-full max-w-6xl flex-1 px-4 py-8">{children}</main>
          <Toaster richColors position="bottom-right" />
        </TooltipProvider>
      </body>
    </html>
  )
}
