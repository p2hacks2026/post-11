"""Loopback WebSocket for the PICO work context editor."""
import asyncio
import json
from typing import Literal

from fastapi import FastAPI, WebSocket, WebSocketDisconnect
from pydantic import BaseModel, ConfigDict, ValidationError

from .debug import allows_websocket
from .work_context import WorkContext, WorkSummary

MAX_MESSAGE_BYTES = 16 * 1024
STATE_POLL_SECONDS = 0.5
BAD_REQUEST = {"type": "error", "code": "bad_request"}


class SaveContext(BaseModel):
    model_config = ConfigDict(strict=True, extra="forbid")

    type: Literal["save"]
    revision: int
    context: WorkSummary


def public_state(context: WorkContext) -> dict:
    state = context.state()
    return {
        "type": "state",
        "revision": state["revision"],
        "context": state["context"],
        "integrating": state["integrating"],
        "consulting": state["consulting"],
        "listening": state["listening"],
        "pending_count": len(state["pending"]),
        "last_integration": state["last_integration"],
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
        last_state = None
        is_ready = False
        try:
            while True:
                if is_ready:
                    current_state = public_state(context)
                    if current_state != last_state:
                        await websocket.send_json(current_state)
                        last_state = current_state

                try:
                    async with asyncio.timeout(STATE_POLL_SECONDS if is_ready else None):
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
                    if kind != "hello":
                        await websocket.send_json(BAD_REQUEST)
                    elif type(message.get("v")) is not int or message["v"] != 1:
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
