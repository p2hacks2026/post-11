"""Receive consented monologue audio and defer recognition during consultations."""
import asyncio
from collections import deque
from dataclasses import dataclass
import time

from starlette.websockets import WebSocketDisconnect, WebSocketState
import numpy as np
from pydantic import ValidationError

from .audio import Audio, utterance_samples
from .language import classify
from .protocol import CLIENT_MESSAGE, Bye, Hello, Ping
from .session import ERROR_MESSAGES, ErrorFrame
from .work_context import utc_now


@dataclass
class RecordedSpeech:
    samples: np.ndarray
    listener: "Listener"
    time: str


class Listener:
    def __init__(self, websocket, inference, state):
        self.websocket = websocket
        self.inference = inference
        self.state = state
        self.audio = None
        self.ready_at = None
        self.receive_task: asyncio.Task | None = None
        self.is_replaced = False
        self.send_lock = asyncio.Lock()

    def clock(self) -> float:
        return (time.perf_counter() - self.ready_at) * 1000

    async def send(self, frame):
        async with self.send_lock:
            await self.websocket.send_json(frame)

    async def error(self, code):
        await self.send(ErrorFrame(code=code, message=ERROR_MESSAGES[code]).model_dump(exclude_none=True))

    async def run(self):
        await self.websocket.accept()
        self.receive_task = asyncio.create_task(self.receive_audio())
        try:
            await self.receive_task
        except WebSocketDisconnect:
            pass
        except asyncio.CancelledError:
            if not self.is_replaced:
                raise
        finally:
            self.drop_queued_audio()
            if self.audio is not None:
                self.audio.close()
                self.audio = None
        if self.is_replaced and self.websocket.application_state is WebSocketState.CONNECTED:
            async with self.send_lock:
                await self.websocket.close()

    async def receive_audio(self):
        while True:
            frame = await self.websocket.receive()
            if frame["type"] == "websocket.disconnect" or not await self.handle(frame):
                return

    async def handle(self, frame) -> bool:
        if frame.get("bytes") is not None:
            if self.audio is None:
                await self.error("bad_request")
            else:
                await self.audio.feed(frame["bytes"], self.clock())
            return True
        try:
            message = CLIENT_MESSAGE.validate_json(frame["text"])
        except ValidationError:
            await self.error("bad_request")
            return True
        if self.audio is None and isinstance(message, Hello):
            return await self.hello(message)
        if self.audio is not None and isinstance(message, Ping):
            await self.send({"type": "pong", "client_ms": message.client_ms, "server_ms": self.clock()})
        elif self.audio is not None and isinstance(message, Bye):
            self.drop_queued_audio()
            await self.websocket.close()
            return False
        else:
            await self.error("bad_request")
        return True

    async def hello(self, message: Hello) -> bool:
        if not (message.consent.mic and message.consent.send_to_pc):
            await self.error("consent_required")
        elif self.inference is None:
            await self.error("model_unavailable")
        else:
            try:
                vad = await asyncio.to_thread(self.inference.vad_factory)
            except Exception:
                await self.error("model_unavailable")
                await self.websocket.close()
                return False
            self.ready_at = time.perf_counter()
            self.start_audio(vad)
            previous = self.state.listener
            if previous is not None:
                previous.is_replaced = True
                previous.receive_task.cancel()
            self.state.listener = self
            await self.send({"type": "ready", "session_id": message.session_id, "server_ms": 0})
            return True
        await self.websocket.close()
        return False

    def start_audio(self, vad):
        self.audio = Audio(
            self.inference, vad, self.clock, self.on_audio, eager_recognition=False,
        )

    def clear_audio(self):
        if self.audio is not None:
            vad = self.audio.vad
            self.audio.close()
            vad.reset()
            self.start_audio(vad)

    def drop_queued_audio(self):
        if self.state.listener is self:
            self.state.listener = None
        queue = self.state.audio_queue
        self.state.audio_queue = deque(
            (speech for speech in queue if speech.listener is not self), maxlen=queue.maxlen,
        )

    async def on_audio(self, frame):
        if frame["type"] == "utterance_final":
            utterance = self.audio.finalized.pop(frame["utterance_id"])
            self.state.audio_queue.append(RecordedSpeech(utterance_samples([utterance]), self, utc_now()))
            self.state.audio_ready.set()


async def recognize_monologues(state):
    while True:
        await state.audio_ready.wait()
        state.audio_ready.clear()
        try:
            await recognize_queued_speech(state)
        except Exception:
            if state.audio_queue:
                state.audio_ready.set()
            await asyncio.sleep(1)


async def recognize_queued_speech(state):
    while state.audio_queue and not state.consultations:
        speech = state.audio_queue.popleft()
        listener = speech.listener
        if state.listener is not listener:
            continue
        generation = state.clear_generation
        def is_current():
            return state.listener is listener and generation == state.clear_generation

        recognition = await listener.inference.transcribe(
            speech.samples, listener.clock, may_start=lambda: is_current() and not state.consultations,
        )
        if not is_current():
            continue
        if recognition is None:
            queue = state.audio_queue
            if len(queue) < queue.maxlen:
                queue.appendleft(speech)
            return
        text = recognition[0]
        if classify(text) == "empty":
            continue
        state.append("monologue", text, timestamp=speech.time)
        try:
            async with asyncio.timeout(1):
                await listener.send({"type": "heard", "chars": len(text), "pending": len(state.pending)})
        except (TimeoutError, RuntimeError, WebSocketDisconnect):
            pass
