"""Loopback WebSocket for the PICO work context editor."""
import asyncio
import json
from typing import Literal

from fastapi import FastAPI, WebSocket, WebSocketDisconnect
from pydantic import BaseModel, ConfigDict, ValidationError

from .debug import allows_websocket
from .work_context import WorkContext, WorkSummary

MAX_MESSAGE_BYTES = 16 * 1024
HELLO_TIMEOUT_SECONDS = 10
STATE_POLL_SECONDS = 0.5
BAD_REQUEST = {"type": "error", "code": "bad_request"}


class EditableContext(WorkSummary):
    # A client can echo this field. WorkSummary.bounded() keeps only editable fields.
    updated_at: object = None


class SaveContext(BaseModel):
    model_config = ConfigDict(strict=True, extra="forbid")

    type: Literal["save"]
    revision: int
    context: EditableContext


def public_state(context: WorkContext) -> dict:
    return {
        "type": "state",
        "revision": context.revision,
        "context": {**context.summary.model_dump(), "updated_at": context.updated_at},
        "integrating": context.integration_task is not None,
        "consulting": context.consultations > 0,
        "listening": context.listener is not None,
        "pending_count": len(context.pending),
        "last_integration": context.last_integration,
    }


def parse_message(text: str) -> dict | None:
    try:
        message = json.loads(text)
    except (ValueError, RecursionError):
        return None
    return message if isinstance(message, dict) else None


def add_context_socket(app: FastAPI, context: WorkContext, port: int, inference):
    @app.websocket("/v1/context")
    async def context_socket(websocket: WebSocket):
        if not allows_websocket(websocket, port):
            await websocket.close(code=1008)
            return
        await websocket.accept()
        loop = asyncio.get_running_loop()
        hello_deadline = loop.time() + HELLO_TIMEOUT_SECONDS
        last_state = None
        is_ready = False
        try:
            while True:
                if not is_ready and loop.time() >= hello_deadline:
                    await websocket.close(code=1008)
                    return
                if is_ready:
                    current_state = public_state(context)
                    if current_state != last_state:
                        await websocket.send_json(current_state)
                        last_state = current_state

                receive_deadline = loop.time() + STATE_POLL_SECONDS if is_ready else hello_deadline
                try:
                    async with asyncio.timeout_at(receive_deadline):
                        frame = await websocket.receive()
                except TimeoutError:
                    continue
                if frame["type"] == "websocket.disconnect":
                    return

                message_text = frame.get("text")
                payload = message_text.encode("utf-8") if message_text is not None else frame["bytes"]
                if len(payload) > MAX_MESSAGE_BYTES:
                    await websocket.send_json(BAD_REQUEST)
                    await websocket.close(code=1009)
                    return
                message = parse_message(message_text or "")
                if message_text is None or message is None:
                    await websocket.send_json(BAD_REQUEST)
                    continue

                kind = message.get("type")
                if not is_ready:
                    version = message.get("v")
                    if kind != "hello" or type(version) is not int:
                        await websocket.send_json(BAD_REQUEST)
                    elif version != 1:
                        await websocket.send_json({"type": "error", "code": "unsupported_version"})
                        await websocket.close(code=1008)
                        return
                    elif message.keys() != {"type", "v"}:
                        await websocket.send_json(BAD_REQUEST)
                    else:
                        is_ready = True
                    continue

                if kind == "save":
                    try:
                        edit = SaveContext.model_validate_json(message_text)
                    except ValidationError:
                        await websocket.send_json(BAD_REQUEST)
                        continue
                    saved = context.save(edit.context, revision=edit.revision)
                    last_state = public_state(context)
                    await websocket.send_json({
                        "type": "saved" if saved else "conflict",
                        "revision": last_state["revision"],
                    })
                    await websocket.send_json(last_state)
                elif message == {"type": "integrate"}:
                    status = context.start_integration(inference())
                    await websocket.send_json({"type": "integration", "status": status})
                elif message == {"type": "ping"}:
                    await websocket.send_json({"type": "pong"})
                else:
                    await websocket.send_json(BAD_REQUEST)
        except WebSocketDisconnect:
            pass
