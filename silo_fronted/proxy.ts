import { NextResponse, type NextRequest } from "next/server"

// Optimistic check only: no login cookie -> the login page. The API checks
// the token itself on every call (an expired cookie gets a 401 there, and
// the session provider sends the user to /login).
//
// The cookie is set by the API (localhost:5014). Cookies don't depend on the
// port, so the UI on localhost:3000 sees it too. Use the same host name for
// both (localhost, not 127.0.0.1).
const COOKIE = "silo_auth"
const PUBLIC = ["/login", "/signup"]

export function proxy(request: NextRequest) {
  const { pathname, search } = request.nextUrl
  if (PUBLIC.some((p) => pathname === p || pathname.startsWith(`${p}/`))) {
    return NextResponse.next()
  }
  if (!request.cookies.has(COOKIE)) {
    const url = request.nextUrl.clone()
    url.pathname = "/login"
    url.search = `?next=${encodeURIComponent(pathname + search)}`
    return NextResponse.redirect(url)
  }
  return NextResponse.next()
}

export const config = {
  // Pages only: not Next's own files or the favicon.
  matcher: ["/((?!_next/|favicon.ico|.*\\.(?:png|jpg|jpeg|svg|ico|webp|txt)$).*)"],
}
