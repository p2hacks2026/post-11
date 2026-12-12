"""Screens shown in PICO, described about once a minute by a local vision model for the work context.

This is not real time. PICO sends a window's frame at most once a minute, when it changed or every
ten minutes, the newest frame of a window replaces one not yet described, and nothing is described
during a consultation. Each description joins the pending statements, which the work context
integrates on its own schedule.
"""
import asyncio
import base64
import binascii
from collections import OrderedDict
import dataclasses
from dataclasses import dataclass
import hashlib
import logging
import os
import time

import httpx
from pydantic import BaseModel, ConfigDict, Field

from .work_context import WorkContext

LOGGER = logging.getLogger(__name__)
VISION_LLM_URL = "http://127.0.0.1:8092"
ROUND_SECS = 60
MAX_DESCRIPTIONS_PER_ROUND = 3
CONSULTATION_POLL_SECS = 5
DESCRIBE_TIMEOUT_SECS = 90
MAX_DESCRIBE_ATTEMPTS = 3
DESCRIPTION_CHARS = 60
MAX_DISPLAY_CHARS = 40
MAX_SCREEN_BYTES = 2 * 1024 * 1024
# Base64 makes the body about 4/3 of the JPEG, plus the small JSON wrapper.
MAX_SCREEN_BODY_BYTES = MAX_SCREEN_BYTES * 4 // 3 + 1024
JPEG_MAGIC = b"\xff\xd8\xff"

DESCRIBE_INSTRUCTION = (
    "画面の画像から、利用者が今している作業を日本語の1文（60字以内）で書く。"
    "使っているアプリ名と、扱っている具体的な題材（見出しやファイル名の語句）を入れる。"
    "画面の文字を書き写さない。パスワード、メールアドレス、電話番号、人名は書かない。"
    "画面から分からない目的や意図は作らない。"
)


def is_screen_context_enabled() -> bool:
    """On unless INSPIRE_SCREEN_CONTEXT turns it off; the model files are checked at startup."""
    return os.getenv("INSPIRE_SCREEN_CONTEXT", "").strip().lower() not in ("0", "false", "off")


class ScreenUpload(BaseModel):
    model_config = ConfigDict(strict=True, extra="forbid")

    display_id: int
    display: str = Field(min_length=1, max_length=MAX_DISPLAY_CHARS)
    jpeg: str = Field(min_length=1)

    def image(self) -> bytes:
        try:
            image = base64.b64decode(self.jpeg, validate=True)
        except binascii.Error:
            raise ValueError("Invalid base64 image.") from None
        if len(image) > MAX_SCREEN_BYTES:
            raise ValueError("Screen image too large.")
        if not image.startswith(JPEG_MAGIC):
            raise ValueError("Screen image is not JPEG.")
        return image


class VisionLlm:
    """The vision llama-server (with its mmproj) that turns one screen into one sentence."""

    def __init__(self, transport: httpx.AsyncBaseTransport | None = None, *, base_url: str = VISION_LLM_URL):
        self.http = httpx.AsyncClient(base_url=base_url, timeout=DESCRIBE_TIMEOUT_SECS, trust_env=False,
                                      transport=transport)

    async def is_ready(self) -> bool:
        try:
            response = await self.http.get("/health", timeout=2)
        except httpx.HTTPError:
            return False
        return response.is_success

    async def describe(self, image: bytes) -> str:
        image_url = "data:image/jpeg;base64," + base64.b64encode(image).decode("ascii")
        response = await self.http.post("/v1/chat/completions", json={
            "messages": [
                {"role": "system", "content": DESCRIBE_INSTRUCTION},
                {"role": "user", "content": [
                    {"type": "image_url", "image_url": {"url": image_url}},
                    {"type": "text", "text": "この画面でしている作業を1文で書いてください。"},
                ]},
            ],
            # LFM3-VL thinks first by default and spends the whole budget on it.
            "max_tokens": 80, "temperature": 0, "stream": False,
            "chat_template_kwargs": {"enable_thinking": False},
        })
        response.raise_for_status()
        content = (response.json()["choices"][0].get("message") or {}).get("content") or ""
        first_line = next((line for line in content.splitlines() if line.strip()), "")
        return " ".join(first_line.split())[:DESCRIPTION_CHARS]

    async def aclose(self):
        await self.http.aclose()


@dataclass(frozen=True)
class WaitingFrame:
    image: bytes
    digest: str
    attempts: int = 0


class ScreenContext:
    def __init__(self, work_context: WorkContext, llm: VisionLlm):
        self.work_context = work_context
        self.llm = llm
        # Keyed by display_id, since two displays can share a name.
        self.waiting: OrderedDict[int, WaitingFrame] = OrderedDict()
        self.described: dict[int, str] = {}
        self.received = asyncio.Event()

    def submit(self, display_id: int, image: bytes) -> bool:
        """Keep the newest frame of a display; False when it matches the last described one."""
        digest = hashlib.sha256(image).hexdigest()
        if self.described.get(display_id) == digest:
            return False
        self.waiting.pop(display_id, None)
        self.waiting[display_id] = WaitingFrame(image, digest)
        self.received.set()
        return True

    def clear(self):
        self.waiting.clear()
        self.described.clear()

    async def describe_periodically(self):
        while True:
            await self.received.wait()
            started = time.monotonic()
            # The conversation model needs the CPU while a consultation is open.
            while self.work_context.consultations:
                await asyncio.sleep(CONSULTATION_POLL_SECS)
            self.received.clear()
            await self._describe_round()
            if self.waiting:
                self.received.set()
            await asyncio.sleep(max(0.0, ROUND_SECS - (time.monotonic() - started)))

    async def _describe_round(self):
        for _ in range(MAX_DESCRIPTIONS_PER_ROUND):
            if not self.waiting or self.work_context.consultations:
                return
            display_id, frame = self.waiting.popitem(last=False)
            clear_generation = self.work_context.clear_generation
            try:
                description = await self.llm.describe(frame.image)
            except Exception:
                # The vision server may still be loading. Try again next round, unless a newer frame came.
                LOGGER.warning("Screen description failed.")
                if frame.attempts + 1 < MAX_DESCRIBE_ATTEMPTS and display_id not in self.waiting:
                    self.waiting[display_id] = dataclasses.replace(frame, attempts=frame.attempts + 1)
                return
            if clear_generation != self.work_context.clear_generation:
                continue
            self.described[display_id] = frame.digest
            # The display name is left out: the integrating model copied it into the memo.
            if description:
                self.work_context.append("screen", description)
