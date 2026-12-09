"""A small async client for Silo.Api that acts as the logged-in user.

It forwards the user's own login cookie (silo_auth), so every call is checked
by the API exactly like a call from the web UI: same user, same groups, same
role. The agent has no credentials of its own.
"""

from __future__ import annotations

from typing import Any

import httpx

AUTH_COOKIE = "silo_auth"


class SiloApiError(Exception):
    """The API refused or failed (problem details), or couldn't be reached (status 0)."""

    def __init__(self, status: int, title: str, detail: str | None = None, output: str | None = None):
        self.status = status
        self.title = title
        self.detail = detail
        self.output = output
        msg = f"{status} {title}" + (f": {detail}" if detail else "")
        if output:
            msg += f"\napk output:\n{output[-1500:]}"
        super().__init__(msg)


class SiloClient:
    def __init__(self, base_url: str, auth_token: str, http: httpx.AsyncClient):
        self.base_url = base_url
        self._cookies = {AUTH_COOKIE: auth_token}
        self._http = http

    async def request(self, method: str, path: str, *, params: Any = None, json: Any = None) -> Any:
        try:
            # No Origin header: the API's CSRF check is for browsers. The cookie
            # is the only credential, and it is the user's own.
            res = await self._http.request(
                method,
                f"{self.base_url}{path}",
                params=params,
                json=json,
                cookies=self._cookies,
                timeout=httpx.Timeout(120.0, connect=5.0),  # apk installs can take a while
            )
        except httpx.HTTPError as e:
            raise SiloApiError(0, "Can't reach the Silo API", type(e).__name__) from e
        if res.status_code >= 400:
            title, detail, output = res.reason_phrase or f"HTTP {res.status_code}", None, None
            try:
                body = res.json()
                title = body.get("title") or title
                detail = body.get("detail")
                output = body.get("output")
                if not detail and isinstance(body.get("errors"), dict):
                    detail = " ".join(m for ms in body["errors"].values() for m in ms)
            except ValueError:
                pass
            raise SiloApiError(res.status_code, title, detail, output)
        if res.status_code == 204 or not res.content:
            return None
        return res.json()

    async def get(self, path: str, **params: Any) -> Any:
        return await self.request("GET", path, params={k: v for k, v in params.items() if v is not None})

    async def post(self, path: str, body: Any = None) -> Any:
        return await self.request("POST", path, json=body)

    async def patch(self, path: str, body: Any) -> Any:
        return await self.request("PATCH", path, json=body)

    async def delete(self, path: str) -> Any:
        return await self.request("DELETE", path)
