"""Bounded, in-memory turn diagnostics and loopback HTTP routes."""
from base64 import b64encode
from datetime import datetime
from hashlib import sha256
from pathlib import Path
import re

from fastapi import FastAPI, HTTPException, Request
from fastapi.responses import HTMLResponse, JSONResponse
from starlette.requests import HTTPConnection

from .language import FIXED_MESSAGE_COUNT, fixed_messages

MAX_DEBUG_TURNS = 200
NO_STORE = {"Cache-Control": "no-store"}
INLINE_SCRIPT = re.compile(r"<script>(.*?)</script>", re.DOTALL)


def page_headers(page: str) -> dict[str, str]:
    hashes = " ".join(
        "'sha256-" + b64encode(sha256(script.encode("utf-8")).digest()).decode("ascii") + "'"
        for script in INLINE_SCRIPT.findall(page)
    )
    scripts = hashes or "'none'"
    return {
        **NO_STORE,
        "Content-Security-Policy": (
            f"default-src 'none'; script-src {scripts}; "
            "style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'"
        ),
    }


def loopback_hosts(port: int) -> set[str]:
    return {f"127.0.0.1:{port}", f"localhost:{port}"}


def has_loopback_host(connection: HTTPConnection, hosts: set[str]) -> bool:
    host_headers = connection.headers.getlist("host")
    return len(host_headers) == 1 and host_headers[0] in hosts


def allows_websocket(connection: HTTPConnection, port: int) -> bool:
    return has_loopback_host(connection, loopback_hosts(port)) and "origin" not in connection.headers


def loopback_guard(port: int):
    hosts = loopback_hosts(port)
    origins = {f"http://{host}" for host in hosts}

    def require_loopback(request: Request):
        if not has_loopback_host(request, hosts):
            raise HTTPException(status_code=404)
        if request.method == "POST":
            content_type = request.headers.get("content-type", "").partition(";")[0].strip().lower()
            if content_type != "application/json":
                raise HTTPException(status_code=415)
            origin_headers = request.headers.getlist("origin")
            if origin_headers and (len(origin_headers) != 1 or origin_headers[0] not in origins):
                raise HTTPException(status_code=403)

    return require_loopback


class DebugTurns:
    def __init__(self):
        self.turns = {}
        self.number = 0
        self.cursor = 1
        self.cleared = 0

    def update(self, session_id: str, turn_id: int, *, existing_only: bool = False, **fields):
        key = (session_id, turn_id)
        turn = self.turns.get(key)
        if turn is None and existing_only:
            return
        self.cursor += 1
        if turn is None:
            self.number += 1
            turn = {
                "number": self.number, "time": datetime.now().astimezone().isoformat(),
                "session_id": session_id, "turn_id": turn_id, "errors": [],
            }
            self.turns[key] = turn
            if len(self.turns) > MAX_DEBUG_TURNS:
                del self.turns[next(iter(self.turns))]
        turn.update(fields, revision=self.cursor)
        return turn

    def error(self, session_id: str, turn_id: int, job_id: str, code: str):
        turn = self.update(session_id, turn_id, job_id=job_id)
        turn["errors"].append({"job_id": job_id, "code": code})

    def since(self, after: int) -> dict:
        return {
            "turns": [turn for turn in reversed(self.turns.values()) if turn["revision"] > after],
            "cursor": self.cursor,
            "cleared": self.cleared,
            "oldest": next(iter(self.turns.values()), {}).get("number"),
        }

    def clear(self):
        self.turns.clear()
        self.cursor += 1
        self.cleared = self.cursor


def add_debug_routes(app: FastAPI, turns: DebugTurns, port: int):
    page = Path(__file__).with_name("debug.html").read_text(encoding="utf-8")
    headers = page_headers(page)
    require_loopback = loopback_guard(port)

    @app.get("/debug", include_in_schema=False)
    async def debug_page(request: Request):
        require_loopback(request)
        return HTMLResponse(page, headers=headers)

    @app.get("/debug/turns", include_in_schema=False)
    async def debug_updates(request: Request):
        require_loopback(request)
        try:
            after = int(request.query_params.get("after", "0"))
        except ValueError:
            raise HTTPException(status_code=422) from None
        updates = turns.since(after)
        if after == 0:
            updates.update(fixed_message_count=FIXED_MESSAGE_COUNT, fixed_messages=fixed_messages())
        return JSONResponse(updates, headers=NO_STORE)

    @app.post("/debug/clear", include_in_schema=False)
    async def clear_debug_turns(request: Request):
        require_loopback(request)
        turns.clear()
        return JSONResponse({"cursor": turns.cursor}, headers=NO_STORE)
