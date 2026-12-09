"""Loopback-only editor for the gateway's in-memory work context."""
from pathlib import Path

from fastapi import FastAPI, HTTPException, Request
from fastapi.responses import HTMLResponse, JSONResponse
from pydantic import ValidationError

from .debug import NO_STORE, loopback_guard, page_headers
from .work_context import WorkContext, WorkSummary


class SaveWorkSummary(WorkSummary):
    revision: int


def add_context_routes(app: FastAPI, context: WorkContext, port: int, inference, on_clear):
    page = Path(__file__).with_name("context.html").read_text(encoding="utf-8")
    require_loopback = loopback_guard(port)
    headers = page_headers(page)

    @app.get("/context", include_in_schema=False)
    async def context_page(request: Request):
        require_loopback(request)
        return HTMLResponse(page, headers=headers)

    @app.get("/context/state", include_in_schema=False)
    async def context_state(request: Request):
        require_loopback(request)
        return JSONResponse(context.state(), headers=NO_STORE)

    @app.post("/context", include_in_schema=False)
    async def save_context(request: Request):
        require_loopback(request)
        try:
            edit = SaveWorkSummary.model_validate_json(await request.body())
        except ValidationError:
            raise HTTPException(status_code=422, detail="Invalid context.") from None
        summary = WorkSummary.model_validate(edit.model_dump(exclude={"revision"}))
        if not context.save(summary, revision=edit.revision):
            return JSONResponse({"status": "conflict"}, status_code=409, headers=NO_STORE)
        return JSONResponse(context.state(), headers=NO_STORE)

    @app.post("/context/integrate", include_in_schema=False)
    async def integrate_context(request: Request):
        require_loopback(request)
        status = context.start_integration(inference())
        codes = {
            "started": 202, "empty": 200, "consulting": 409,
            "integrating": 409, "backoff": 409, "unavailable": 503,
        }
        return JSONResponse({"status": status}, status_code=codes[status], headers=NO_STORE)

    @app.post("/context/clear", include_in_schema=False)
    async def clear_context(request: Request):
        require_loopback(request)
        on_clear()
        return JSONResponse(context.state(), headers=NO_STORE)
